using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using ExplorerX.Shell32;
using ExplorerX.Utils;

namespace ExplorerX.Models;

/// <summary>
/// 主页，也就是“此电脑”
/// </summary>
internal sealed class HomeFolderItem : FolderItem, ISpecialFolder {
	public static HomeFolderItem Singleton { get; }

	public CSIDL Csidl => CSIDL.Drives;

	// 单例缓存：每次 get 都 SHGetSpecialFolderLocation 会泄漏 pidl（COM 内存），缓存一次进程级复用
	// v1.2.9：B4A-55 —— 惰性缓存加锁（原实现无同步：并发双重获取时两次调用都会拿到 pidl，
	// 后写覆盖先写，先前那份无人释放——每次竞态泄漏一份 shell 内存）。
	// 用 IntPtr.Zero 作"未初始化"哨兵 + 锁内检查；失败时 ThrowExceptionForHR 抛出、不缓存不可靠值
	private IntPtr cachedIdList;
	private readonly object idListLock = new();

	public IntPtr IdList {
		get {
			lock (idListLock) {
				if (cachedIdList == IntPtr.Zero) {
					Marshal.ThrowExceptionForHR(Shell32Interop.SHGetSpecialFolderLocation(IntPtr.Zero, Csidl, out var pIdList));
					cachedIdList = pIdList;
				}
				return cachedIdList;
			}
		}
	}

	static HomeFolderItem() {
		Singleton = new HomeFolderItem();
		RegisterSpecialFolder("$Home", Singleton, PathType.Home);
	}

	private HomeFolderItem() {
		FullPath = "$Home";
		Name = Strings.Resources.ThisPC;
		Type = Strings.Resources.Home;
		Icon = IconHelper.ComputerBitmapImage;
		IsReadonly = IsVirtual = true;
	}

	public override string DisplayText => Name;

	protected override void LoadAttributes() {
		throw new InvalidOperationException();
	}

	protected override void LoadIcon() { }

	protected override bool InternalRename(string newName) {
		throw new InvalidOperationException();
	}

	public override List<FileListViewItem> EnumerateItems(string? selectedPath, in LoadDetailsOptions options, out FileListViewItem? selectedItem, CancellationToken token) {
		selectedItem = null;
		var list = new List<FileListViewItem>();
		foreach (var drive in DriveInfo.GetDrives()) {
			if (token.IsCancellationRequested) {
				return list;
			}
			var item = new DiskDriveItem(drive);
			list.Add(item);
			if (drive.Name == selectedPath) {
				item.IsSelected = true;
				selectedItem = item;
			}
		}
		return list;
	}
}
