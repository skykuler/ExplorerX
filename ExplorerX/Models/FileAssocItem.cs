using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Services;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using ExplorerX.Utils.Collections;
using static ExplorerX.Shell32.Shell32Interop;

namespace ExplorerX.Models;

/// <summary>
/// 文件关联项，即“打开方式”
/// </summary>
public class FileAssocItem {
	public ImageSource? Icon { get; }

	public string Description { get; }

	private readonly IAssocHandler assocHandler;

	public FileAssocItem(IAssocHandler assocHandler) {
		this.assocHandler = assocHandler;
		assocHandler.GetUIName(out var desc);
		Description = desc;
		// @{Microsoft.Windows.Photos_2021.21120.8011.0_x64__8wekyb3d8bbwe?ms-resource://Microsoft.Windows.Photos/Files/Assets/PhotosAppList.png}
		assocHandler.GetIconLocation(out var iconPath, out _);
		// v1.2.9：B4A-53 —— COM 返回的 iconPath 可能为 null：原判 "== string.Empty" 拦不住 null，
		// 下一行 iconPath[0] 直接 NRE，被调用方的 per-item catch 吞掉后表现为"打开方式少一项"
		if (string.IsNullOrEmpty(iconPath)) {
			return;
		}
		if (iconPath[0] != '@') {
			Icon = IconHelper.GetSmallIcon(iconPath, false);
		} else {  // 说明是UWP应用，要根据包名找到应用位置，之后获取最合适大小的icon
			// 形如 @{包名?资源路径}：? 与 /Files 都必须存在，否则下面的切片会越界（Index 为 -1 时 [2..-1] 直接抛异常）
			var index = iconPath.IndexOf('?');
			if (index < 2) {  // 至少要能切出 "@{" 之后的包名
				Icon = null;
				return;
			}
			var appxName = iconPath[2..index];
			var appxPath = AppxPackage.GetFullPathByPackageName(appxName);
			if (appxPath == null) {
				return;
			}
			index = iconPath.IndexOf("/Files", index, StringComparison.Ordinal);
			if (index < 0 || index + 7 >= iconPath.Length) {  // 找不到资源目录或路径过短：无法定位图标
				Icon = null;
				return;
			}
			var relativeImagePath = iconPath[(index + 7)..^1];
			var imagePath = AppxPackage.FindMinimumQualifiedImagePath(appxPath, relativeImagePath, 30);
			if (imagePath == null) {
				return;
			}
			var bitmap = new BitmapImage();
			bitmap.BeginInit();
			using var fs = File.OpenRead(imagePath);
			bitmap.StreamSource = fs;
			bitmap.CacheOption = BitmapCacheOption.OnLoad;
			bitmap.EndInit();
			bitmap.Freeze();
			Icon = bitmap;
		}
	}

	public void Run(string args) {
		Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(args, null, GUID_IShellItem, out var item));
		try {
			item.BindToHandler(null, BHID_DataObject, typeof(IDataObject).GUID, out var pDataObject);
			if (pDataObject != IntPtr.Zero) {
				// v1.4.7（F-001）：GetTypedObjectForIUnknown<T> 包装 RCW 后会 Marshal.Release 原始引用
				// （原实现直接 GetTypedObjectForIUnknown 从未释放 → 每次调用泄漏 1 个 IDataObject 引用）
				var dataObj = GetTypedObjectForIUnknown<IDataObject>(pDataObject);
				try {
					assocHandler.Invoke(dataObj);
				} finally {
					Marshal.ReleaseComObject(dataObj);
				}
			}
		} finally {
			Marshal.ReleaseComObject(item);
		}
	}

	/// <summary>
	/// 所有的打开者，可以通过文件拓展名来查找
	/// </summary>
	// 容量上限 200：浏览大量不同扩展名并右键时缓存不再无限增长（每条含 COM 关联对象）。
	// COM 对象释放路径说明：每个 FileAssocItem 持有 IAssocHandler（RCW）。LimitedDictionary 淘汰时只移除引用、
	// 不显式调用 ReleaseComObject——RCW 被 GC 回收时 CLR 会自动释放其持有的 COM 引用，因此不会无限泄漏
	// （驻留上限 = 200 个扩展名 × 最多 5 个关联程序）。
	// 刻意不做显式释放：右键菜单打开期间 UI 仍持有列表元素（FileListView.FileAssocList），
	// 若在淘汰回调中立即 Release，用户点击菜单项时 Run() 调用 Invoke 会抛 InvalidComObjectException 导致进程崩溃，
	// 内存驻留有界而崩溃不可接受，故选择交给 GC 回收
	private static readonly LimitedDictionary<string, IReadOnlyList<FileAssocItem>> FileAssocLists = new(200);

	private const int SingleFileAssocMaxItemCount = 5;

	public static IReadOnlyList<FileAssocItem> GetAssocList(string extension) {
		// LimitedDictionary 线程安全且容量有上限；GetOrAdd 的工厂在锁内执行，
		// 同一扩展名并发查询只会构建一次（原实现"查询-构建-写入"无锁，会重复创建 COM 关联对象并相互覆盖）
		return FileAssocLists.GetOrAdd(extension, static ext => BuildAssocList(ext));
	}

	private static IReadOnlyList<FileAssocItem> BuildAssocList(string extension) {
		var list = new List<FileAssocItem>();
		Marshal.ThrowExceptionForHR(SHAssocEnumHandlers(extension, AssocFilter.Recommended, out var handlers));
		try {
			var count = 0;
			while (count++ < SingleFileAssocMaxItemCount && handlers.Next(1, out var assocHandler, out var fetched) >= 0 && fetched > 0) {
				try {
					list.Add(new FileAssocItem(assocHandler));
				} catch (Exception e) {
					Service.Resolve<ILoggerService>().Exception(e, false);
				}
			}
		} finally {
			// handlers.Next 抛 COM 异常时也要释放枚举器，避免 COM 对象泄漏
			Marshal.ReleaseComObject(handlers);
		}

		// 缓存并返回只读视图：调用方拿到的是缓存本体时可以被随意增删，会污染后续查询（如右键菜单多出重复项）
		return list.AsReadOnly();
	}
}