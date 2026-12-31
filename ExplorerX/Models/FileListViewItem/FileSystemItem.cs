using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using ExplorerX.Database;
using ExplorerX.Views.Controls;
using File = System.IO.File;

namespace ExplorerX.Models;

public abstract class FileSystemItem : FileListViewItem {
	protected FileSystemInfo? FileSystemInfo { get; init; }

	/// <summary>
	/// 自动更新UI
	/// </summary>
	public DateTime DateModified {
		get => dateModified;
		protected set {
			if (dateModified != value) {
				dateModified = value;
				OnPropertyChanged();
			}
		}
	}

	// 尚未懒加载时的哨兵值：按日期排序时这些项排在最后。
	// 不在构造时直接读文件系统时间——枚举路径（FileSystemItemEnumerator）只拿到路径，
	// 提前读取会给每个项多加一次磁盘 IO，大目录下明显拖慢首屏；
	// 真实值由 LoadAttributes 在后台填充并触发通知（列表启用实时排序，会随之重排）。
	// 枚举阶段由 PresetTimestamps 以字段直写方式预填（零通知，见其注释）
	private DateTime dateModified = DateTime.MaxValue;

	/// <summary>
	/// 自动更新UI
	/// </summary>
	public DateTime DateCreated {
		get => dateCreated;
		protected set {
			if (dateCreated != value) {
				dateCreated = value;
				OnPropertyChanged();
			}
		}
	}

	private DateTime dateCreated = DateTime.MaxValue;

	public override string? GetRenameName() {
		return Name;
	}

	protected override bool InternalRename(string newName) {
		var basePath = Path.GetDirectoryName(FullPath);
		if (basePath == null) {
			throw new InvalidOperationException();
		}

		// 扩展名比较必须忽略大小写：Windows 文件名大小写不敏感，
		// 把 "a.txt" 改成 "a.TXT" 并未改变文件类型，原实现会误弹"确认更改扩展名"对话框
		if (!string.Equals(Path.GetExtension(FullPath), Path.GetExtension(newName), StringComparison.OrdinalIgnoreCase)) {
			// 后台线程（批量重命名）中弹窗需封送到 UI 线程，否则 InvalidOperationException，
			// 被 per-item catch 吞掉后表现为"批量重命名扩展名变更全部失败且原因不可读"
			var dispatcher = Application.Current?.Dispatcher;
			bool confirmed;
			if (dispatcher == null || dispatcher.CheckAccess()) {
				confirmed = ContentDialog.ShowWithDefault(Settings.CommonSettings.DontAskWhenChangeExtension, Strings.Resources._AreYouSureToChangeExtension);
			} else {
				confirmed = dispatcher.Invoke(() => ContentDialog.ShowWithDefault(Settings.CommonSettings.DontAskWhenChangeExtension, Strings.Resources._AreYouSureToChangeExtension));
			}
			if (!confirmed) {
				return false;
			}
		}

		var newPath = Path.Combine(basePath, newName);
		if (IsFolder) {
			Directory.Move(FullPath, newPath);
		} else {
			File.Move(FullPath, newPath, false);
		}
		return true;
	}

	/// <summary>
	/// 重新加载图标和详细信息
	/// </summary>
	/// <summary>
	/// 重新加载图标与属性。
	/// 必须容忍失败：文件可能已被外部删除/改名/权限不足（LoadAttributes 直接读 FileInfo.Length），
	/// 调用点包括后台线程与 async void 事件链，异常逃逸会导致进程崩溃。
	/// </summary>
	public void Refresh() {
		try {
			LoadIcon();
		} catch (Exception e) {
			Debug.WriteLine("[FileSystemItem] 刷新图标失败: " + e.Message);
		}
		try {
			LoadAttributes();
		} catch (FileNotFoundException) {
			// 文件已被删除：保留现有信息，后续由监视器移除该条目
		} catch (DirectoryNotFoundException) {
			// 目录已被删除：同上
		} catch (Exception e) {
			Debug.WriteLine("[FileSystemItem] 刷新属性失败: " + e.Message);
		}
	}

	/// <summary>
	/// v1.4.7（PF-011）：仅重载图标（视图切换 UseLargeIcon 变化时用）——不重读文件属性/时间戳
	/// （省掉逐项磁盘属性 IO）。与 Refresh 一样内部隔离异常（文件可能已被删除）。
	/// </summary>
	public void RefreshIconOnly() {
		try {
			LoadIcon();
		} catch (Exception e) {
			Debug.WriteLine("[FileSystemItem] 刷新图标失败: " + e.Message);
		}
	}

	/// <summary>
	/// 用枚举阶段已获得的时间戳预填日期。
	/// FileSystemEntry 在枚举时已由系统一并返回这些值，预填零额外 IO；
	/// 好处是列表首次排序即为正确顺序，而不是"先全部按哨兵值排在末尾、
	/// 懒加载后再逐个跳到正确位置"——后者在按修改时间排序时表现为列表持续抖动。
	/// 注意：仅预填，真实值仍由 LoadAttributes 覆盖（文件可能已被外部修改）
	///
	/// 用字段直写而非属性 setter：枚举发生在后台线程，此刻这些项还没进 UI 集合，
	/// setter 触发的属性通知会按每项 2 属性 × 2 通知 = 4 次 Dispatcher.BeginInvoke 排队，
	/// 大目录（数千项）瞬间灌入上万个无用 UI 回调（枚举完成后的 AddRange 会全量重建绑定，
	/// 这些通知没有任何订阅者）——纯浪费的 UI 线程工作量，EDR 环境下调度开销被进一步放大。
	/// </summary>
	internal void PresetTimestamps(DateTime lastWriteTime, DateTime creationTime) {
		if (lastWriteTime != default) {
			dateModified = lastWriteTime;
		}
		if (creationTime != default) {
			dateCreated = creationTime;
		}
	}

	/// <summary>
	/// 用于虚拟文件或者文件夹，继承的类初始化
	/// </summary>
	/// <param name="isFolder"></param>
	protected FileSystemItem(bool isFolder) : base(isFolder, LoadDetailsOptions.Default) { }

	protected FileSystemItem(string fullPath, string name, ImageSource? defaultIcon) : base(fullPath, name, defaultIcon, LoadDetailsOptions.Default) { }

	protected FileSystemItem(string fullPath, string name, bool isFolder, LoadDetailsOptions options) : base(fullPath, name, isFolder, options) { }

	protected FileSystemItem(string fullPath, string name, ImageSource? defaultIcon, LoadDetailsOptions options) : base(fullPath, name, defaultIcon, options) { }

	protected FileSystemItem(FileSystemInfo fileSystemInfo, bool isFolder, LoadDetailsOptions options) : base(fileSystemInfo.FullName, fileSystemInfo.Name, isFolder, options) {
		FileSystemInfo = fileSystemInfo;
	}

	protected FileSystemItem(FileSystemInfo fileSystemInfo, ImageSource? defaultIcon, LoadDetailsOptions options) : base(fileSystemInfo.FullName, fileSystemInfo.Name, defaultIcon, options) {
		FileSystemInfo = fileSystemInfo;
	}
}
