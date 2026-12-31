using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using ExplorerX.Utils.Enumerators;

namespace ExplorerX.Models;

public class FolderItem : FileSystemItem {
	/// <summary>
	/// 注册的路径解析器
	/// </summary>
	public static readonly HashSet<Func<string, (FolderItem?, PathType)>> PathParsers = new();

	// 原有一个"文件夹是否为空"的长期缓存（LimitedDictionary）已删除：该缓存从不失效，
	// 在别处新建/删除子项后仍会给出旧结论（例如刚建了文件的目录仍被当成空目录）。
	// 现在每次 LoadAttributes 重新判定（见 LoadAttributes），代价是一次 PathIsDirectoryEmpty 调用。
	private static readonly Dictionary<string, (FolderItem, PathType)> SpecialFolderDictionary = new();

	/// <summary>
	/// 注册一个特殊文件夹，以"$"开头
	/// </summary>
	/// <param name="fullPath"></param>
	/// <param name="singleton"></param>
	/// <param name="pathType"></param>
	public static void RegisterSpecialFolder(string fullPath, FolderItem singleton, PathType pathType) {
		if (fullPath.Length == 0 || fullPath[0] != '$') {
			throw new ArgumentException(@"fullPath must start with '$'", nameof(fullPath));
		}

		SpecialFolderDictionary.Add(fullPath, (singleton, pathType));
	}

	/// <summary>
	/// 将所给的path解析为FolderItem对象，如果出错抛出异常，如果没有出错，但格式不支持，返回null
	/// </summary>
	/// <param name="path"></param>
	/// <returns></returns>
	public static (FolderItem?, PathType) ParsePath(string path) {
		// TODO: Shell位置解析
		if (path == "ThisPC".L() || path.ToUpper() is "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" or "::{5E5F29CE-E0A8-49D3-AF32-7A7BDC173478}") {  // 加载“此电脑”
			return (HomeFolderItem.Singleton, PathType.Home);
		}

		if (SpecialFolderDictionary.TryGetValue(path, out var specialFolder)) {
			return specialFolder;
		}

		path = Environment.ExpandEnvironmentVariables(path).Replace('/', '\\').TrimEnd('\\');

		// 网络路径（UNC，形如 \\server\share）：原实现会落到 PathParsers，最终被当作命令用 where.exe 查找并弹错误框。
		// 这里直接按目录处理：存在就正常打开，不存在抛 IOException 由调用方提示"无法打开路径"，不做命令查找
		if (path.StartsWith(@"\\", StringComparison.Ordinal)) {
			if (Directory.Exists(path)) {
				return (new FolderItem(new DirectoryInfo(path), LoadDetailsOptions.Default), PathType.LocalFolder);
			}
			throw new IOException("#PathNotExistOrAccessDenied".L());
		}

		if (path.Length >= 2) {
			if (path[0] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') && path[1] == ':') {  // 以驱动器作为开头，表示是本地的目录
				if (path.Length == 2) {  // 长度为2，表示本地驱动器根目录 TODO: 可能为映射的网络驱动器
					if (Directory.Exists(path)) {
						return (new DiskDriveItem(new DriveInfo(path[..1])), PathType.LocalFolder);
					}
					throw new IOException("#PathNotExistOrAccessDenied".L());
				}
				// 本地的一个文件地址（先按普通目录解析：存在名为 "xxx.zip" 的真实文件夹时优先当文件夹）
				if (Directory.Exists(path)) {
					return (new FolderItem(new DirectoryInfo(path), LoadDetailsOptions.Default), PathType.LocalFolder);
				}
			// zip：可能是压缩包本身（F:\a.zip），也可能是包内路径（F:\a.zip\dir）。
			// 用 OrdinalIgnoreCase 识别 .ZIP；并要求 .zip 后紧跟路径分隔符或字符串结束，
			// 避免把 "x.zipx" 之类的名字误判；构造前校验压缩包确实存在
			// v1.2.9：B4A-41 —— 改为从最右 ".zip" 开始回溯：名字含多个 .zip 时（"a.zip.zip"），
			// 首个匹配（原 IndexOf）得到 "a.zip" 校验失败后直接放弃整个分支，导致真实存在的 "a.zip.zip" 被当成普通文件；
			// 嵌套路径 "…\a.zip\b.zip\f" 也需先试最右候选、失败后回退到外层真实包
			var zipIndex = path.LastIndexOf(".zip", StringComparison.OrdinalIgnoreCase);
			while (zipIndex != -1) {
				if ((zipIndex + 4 == path.Length || path[zipIndex + 4] == '\\') && File.Exists(path[..(zipIndex + 4)])) {
					var zipPath = path[..(zipIndex + 4)];
					return (new ZipFolderItem(path, zipPath), PathType.Zip);
				}
				zipIndex = zipIndex == 0 ? -1 : path.LastIndexOf(".zip", zipIndex - 1, StringComparison.OrdinalIgnoreCase);
			}
				if (File.Exists(path)) {
					return (null, PathType.LocalFile);
				}
				throw new IOException("#PathNotExistOrAccessDenied".L());
			}
		}
		return PathParsers.Select(pathParser => pathParser.Invoke(path)).FirstOrDefault(static result => result.Item1 != null, (null, PathType.Unknown));
	}

	/// <summary>
	/// 目录是否不可写。v1.4.7（F-017）：改为可变属性并按真实属性计算——
	/// 真实目录在 <see cref="LoadAttributes"/> 中按"目录 ReadOnly 位 或 所在卷为只读卷（光驱/只读介质）"更新；
	/// 虚拟目录（主页/zip 内路径等）显式置 true。原实现只在 主页/zip 侧栏 节点置 true，
	/// 真实只读目录与 ZipFolderItem 恒 false（只读卷上 Cut 仍按移动执行；zip 内目录放行不可用的编辑命令）
	/// </summary>
	public bool IsReadonly { get; protected set; }

	/// <summary>
	/// 是否为虚拟文件夹，如主页就是
	/// </summary>
	public bool IsVirtual { get; protected init; }

	private bool isEmptyFolder;

	protected FolderItem() : base(true) { }

	protected FolderItem(string fullPath, string name, ImageSource? defaultIcon) : base(fullPath, name, defaultIcon) {
		IsFolder = true;
	}

	public FolderItem(DirectoryInfo directoryInfo, LoadDetailsOptions options) : base(directoryInfo, IconHelper.FolderDrawingImage, options) {
		IsFolder = true;
		FileSize = -1;
	}

	/// <summary>
	/// 供"没有真实 DirectoryInfo"的虚拟文件夹（如 zip 内路径）使用。
	/// 原 ZipFolderItem 走 DirectoryInfo 版本并传 null，会在取 directoryInfo.FullName 时抛 NullReferenceException
	/// </summary>
	protected FolderItem(string fullPath, LoadDetailsOptions options) : base(fullPath, Path.GetFileName(fullPath), true, options) {
		IsFolder = true;
		FileSize = -1;
	}

	public override string DisplayText => Name;

	protected override void LoadAttributes() {
		if (FileSystemInfo == null) {
			return;
		}
		isEmptyFolder = FolderUtils.IsEmptyFolder(FullPath);
		Type = isEmptyFolder ? "EmptyFolder".L() : "Folder".L();
		// LazyLoad 里 LoadIcon 先于 LoadAttributes 执行，这里拿到"是否为空"的最新结论后同步一次图标，
		// 否则新建的 FolderItem 会先把空目录显示成普通文件夹图标（原实现靠一个永不失效的缓存来兜底）
		Icon = isEmptyFolder ? IconHelper.EmptyFolderDrawingImage : IconHelper.FolderDrawingImage;
		var directoryInfo = (DirectoryInfo)FileSystemInfo;
		directoryInfo.Refresh();
		// v1.4.7（F-017）：IsReadonly 按真实属性计算——目录自身的 ReadOnly 位，或所在卷是只读卷（光驱/只读介质）
		IsReadonly = directoryInfo.Attributes.HasFlag(FileAttributes.ReadOnly) || IsOnReadOnlyVolume(FullPath);
		DateModified = directoryInfo.LastWriteTime;
		DateCreated = directoryInfo.CreationTime;
		if (directoryInfo.Attributes.HasFlag(FileAttributes.Hidden)) {
			Opacity = 0.5d;
		}
	}

	/// <summary>v1.4.7（F-017）：按卷根缓存"是否只读卷"（LoadAttributes 对每个文件夹项都会调用，避免重复查卷信息）</summary>
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ReadOnlyVolumeCache = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>v1.4.7（F-017）：所在卷是否为只读介质（光驱/CD-ROM 等）。查询失败按非只读处理</summary>
	private static bool IsOnReadOnlyVolume(string path) {
		try {
			var root = Path.GetPathRoot(path);
			if (string.IsNullOrEmpty(root)) {
				return false;
			}
			return ReadOnlyVolumeCache.GetOrAdd(root, static r => {
				try {
					// .NET 的 DriveInfo 没有"卷只读"标志；光驱/刻录盘是 Windows 上最常见的只读介质
					return new DriveInfo(r).DriveType == DriveType.CDRom;
				} catch {
					return false;
				}
			});
		} catch {
			return false;
		}
	}

	protected override void LoadIcon() {
		if (isEmptyFolder) {
			Icon = IconHelper.EmptyFolderDrawingImage;
		} else {
			Icon = IconHelper.FolderDrawingImage;
		}
	}

	/// <summary>
	/// zip 内条目的图标判定：根条目用 .zip 图标，有子项用文件夹图标，否则用空文件夹图标。
	/// ZipFolderItem（主视图）与 FolderOnlyItem（侧边栏 zip 树）共用，避免两处重复实现
	/// </summary>
	protected static ImageSource GetZipEntryIcon(bool isZipRoot, bool hasChildren) {
		if (isZipRoot) {
			return IconHelper.GetSmallIcon(".zip", true);
		}
		return hasChildren ? IconHelper.FolderDrawingImage : IconHelper.EmptyFolderDrawingImage;
	}

	/// <summary>
	/// 枚举当前目录下的文件项
	/// </summary>
	/// <param name="selectedPath">筛选选中的项</param>
	/// <param name="options"></param>
	/// <param name="selectedItem"></param>
	/// <param name="token"></param>
	/// <returns></returns>
	public virtual List<FileListViewItem> EnumerateItems(string? selectedPath, in LoadDetailsOptions options, out FileListViewItem? selectedItem, CancellationToken token) {
		selectedItem = null;
		var list = new List<FileListViewItem>();
		// 谢谢微软喵！谢谢微软喵！谢谢微软喵！谢谢微软喵！谢谢微软喵！谢谢微软喵！谢谢微软喵！谢谢微软喵！谢谢微软喵！
		foreach (var fileSystemItem in new FileSystemItemEnumerator(FullPath, options)) {
			if (token.IsCancellationRequested) {
				return list;
			}
			list.Add(fileSystemItem);
			if (fileSystemItem.FullPath == selectedPath) {
				fileSystemItem.IsSelected = true;
				selectedItem = fileSystemItem;
			}
		}
		return list;
	}
}

/// <summary>
/// 表示Shell中的特殊文件夹，他有自己的CSIDL并且可以获取IdList
/// </summary>
public interface ISpecialFolder {
	CSIDL Csidl { get; }

	IntPtr IdList { get; }
}