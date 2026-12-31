using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ExplorerX.Utils;
using ExplorerX.Utils.Collections;
using ExplorerX.Utils.Enumerators;

namespace ExplorerX.Models;

/// <summary>
/// 只显示文件夹，可枚举子文件夹
/// </summary>
public sealed class FolderOnlyItem : FolderItem {
	/// <summary>
	/// 此电脑
	/// </summary>
	public static FolderOnlyItem Home { get; } = new(Strings.Resources.ThisPC, null);

	/// <summary>
	/// 充当占位项目，以便展开
	/// </summary>
	public static FolderOnlyItem DefaultItem { get; } = new(Strings.Resources.Loading, Home);

	/// <summary>
	/// 充当占位项目，以便展开
	/// </summary>
	public static FolderOnlyItem EmptyItem { get; } = new(Strings.Resources.EmptyFolder, Home);

	private static readonly ReadOnlyCollection<FolderOnlyItem> LoadingChildren = new(new List<FolderOnlyItem> { DefaultItem });

	private static readonly ReadOnlyCollection<FolderOnlyItem> EmptyChildren = new(new List<FolderOnlyItem> { EmptyItem });

	public override string DisplayText => Name;

	/// <summary>
	/// 取消上一次枚举用的取消源。折叠/重新展开都会替换并释放旧实例；
	/// v1.2.9：B4A-56 —— 本类没有 IDisposable：作为静态单例（Home/DefaultItem/EmptyItem）与侧边栏树节点的
	/// 长期存活对象，cts 的收尾依赖"每次操作替换+Dispose 旧值"（见 ResetCancellation），
	/// 进程退出时残余实例由 OS 统一回收，属可接受的进程级生命周期
	/// </summary>
	private CancellationTokenSource cts = new();

	/// <summary>
	/// 取消上一次枚举并释放旧的取消源，再为本次枚举创建新的。
	/// 原实现每次展开都直接 new 且旧实例从不 Dispose（CancellationTokenSource 及其注册的回调长期驻留）。
	/// 先 Cancel 再 Dispose 是安全的：已取消的令牌读取 IsCancellationRequested 不依赖已释放的内部状态，
	/// 后台任务不会因此抛 ObjectDisposedException
	/// </summary>
	private void ResetCancellation() {
		var old = cts;
		cts = new CancellationTokenSource();
		old.Cancel();
		old.Dispose();
	}

	private readonly string? zipPath;
	/// <summary>
	/// 用于存储zip里的相对路径，注意是/而不是\
	/// </summary>
	private readonly string? relativePath;

	/// <summary>
	/// v1.4.7（PF-013）：是否已知"有子项"（zip 子目录在展开枚举时由条目名直接推导并传入）。
	/// null = 尚未知（由 <see cref="HasChildren"/> 现算并回填）；有值后 LoadIcon / 再次展开不再开包全扫。
	/// </summary>
	private bool? hasChildren;

	private FolderOnlyItem(string name, FolderOnlyItem? parent) : base(parent == null ? "$Home" : "$Unknown", name, null) {
		if (parent == null) {
			InitializeChildren();
			UpdateDriveChildren();
			Parent = this;
		} else {
			IsEnabled = false;
			Parent = parent;
		}
		IsVirtual = true;
	}

	/// <summary>
	/// 用于初始化zip
	/// </summary>
	/// <param name="zipPath"></param>
	/// <param name="relativePath"></param>
	/// <param name="parent"></param>
	public FolderOnlyItem(string zipPath, string relativePath, FolderOnlyItem parent, bool? hasChildren = null) : 
		base(relativePath == string.Empty ? zipPath : zipPath + '\\' + relativePath.Replace('/', '\\'),
			relativePath == string.Empty ? Path.GetFileName(zipPath) : Path.GetFileName(relativePath),
			null) {

		// 原写法两处问题：1) 直接切 [^4..]——文件名不足 4 字符（如 "a.b"）时会越界；
		// 2) 后缀用 != 比较——大小写敏感，".ZIP" 会被误判为"不是压缩包"直接抛异常。
		// 现改为前置长度判断（拦截过短路径）+ EndsWith(OrdinalIgnoreCase)（Windows 文件名不区分大小写）
		if (zipPath.Length < 4 || !File.Exists(zipPath) || !zipPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) {
			throw new ArgumentException("Not a zip file");
		}

		FileSystemInfo = new FileInfo(zipPath);
		this.zipPath = zipPath;
		this.relativePath = relativePath;
		// v1.4.7（PF-013）：展开枚举时可由条目名直接推导"是否有子项"，传入后免去每个子目录各开一次包全扫
		this.hasChildren = hasChildren;
		Parent = parent;
		IsReadonly = true;
		InitializeChildren();
	}

	public FolderOnlyItem(DirectoryInfo directoryInfo, FolderOnlyItem parent) : base(directoryInfo.FullName, directoryInfo.Name, null) {
		Parent = parent;
		InitializeChildren();
	}

	/// <summary>
	/// 非空表示这是盘符段，图标延迟到 LoadIcon 后台加载（避免路径切换时同步 SHGetFileInfo）
	/// </summary>
	private readonly string? driveName;

	public FolderOnlyItem(DriveInfo driveInfo): base(driveInfo.Name, DriveUtils.GetFriendlyName(driveInfo), null) {
		Parent = Home;
		InitializeChildren();
		driveName = driveInfo.Name;
	}

	/// <summary>
	/// 需要注意的是，这个只看有没有文件夹或者zip
	/// </summary>
	/// <returns></returns>
	private bool HasChildren() {
		// v1.4.7（PF-013）：zip 子目录的"是否有子项"结论已由展开枚举推导（或此前扫描过并回填）——
		// 直接返回，不再重复开包全表扫描（原实现每个子目录构造时 + LoadIcon 各扫一次 → 2F 次开包）
		if (hasChildren.HasValue) {
			return hasChildren.Value;
		}
		if (zipPath != null) {
			System.Diagnostics.Debug.Assert(relativePath != null);
			// v1.2.9：B4A-48 —— 打开 zip 的编码统一走 FileUtils.ZipEntryEncoding（GBK 回退，UTF-8 标志条目不受影响）。
			// 原实现此处用 OpenRead（默认编码）：无标志 GBK 条目名被 UTF-8 误解码成乱码，
			// 下方 StartsWith(slashRelativePath) 与正确的 relativePath 比对恒失败，中文名目录图标被误判为空文件夹
			using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Read, FileUtils.ZipEntryEncoding);
			// zip 条目名固定用 '/' 分隔，而 relativePath 可能含 '\'（Path.Combine 生成）：
			// 必须先统一分隔符再比较，否则只有带子文件夹的路径会漏判（与 IsExpanded 的处理保持一致）
			var slashRelativePath = relativePath.Replace('\\', '/');
			if (slashRelativePath.Length > 0 && !slashRelativePath.EndsWith('/')) {
				slashRelativePath += '/';
			}
			var result = zip.Entries.Select(static e => e.FullName)
				.Where(entryName => entryName.StartsWith(slashRelativePath, StringComparison.Ordinal))
				.Any(entryName => entryName[slashRelativePath.Length..].Contains('/'));
			hasChildren = result;   // v1.4.7（PF-013）：回填缓存（后续 LoadIcon/再次展开不再开包全扫）
			return result;
		}
		return Directory.Exists(FullPath) && new FolderOnlyItemEnumerator(FullPath, null!).Any();
	}

	private void InitializeChildren() {
		// v1.4.7（PF-013）：zip 子目录在展开枚举时已由条目名推导出"是否有子项"（hasChildren 有值）——
		// 直接按结论初始化，不再每建一个子目录就后台开一次包全表扫描（HasChildren）
		if (hasChildren.HasValue) {
			if (hasChildren.Value) {
				Children = LoadingChildren;
				EnsureActualChildren();
			}
			return;
		}
		Task.Run(() => {
			try {
				if (HasChildren()) {
					Children = LoadingChildren;
					EnsureActualChildren();  // v1.2.9：B4A-50 —— 与展开路径共用同一份集合（锁内单次创建）
				}
			} catch (Exception ex) {
				// v1.3.5（P2 修复）：驱动器枚举失败后 Children 会停在 LoadingChildren 占位节点，
				// 树节点永久显示"加载中"且不可恢复（只有折叠再展开才会重试）。
				// 复位为空子项集合并留日志，让状态机可回到"按需重试"。
				App.Log("[FolderOnly] 枚举子项失败（已复位为空）: " + FullPath + " | " + ex.Message);
				Children = EmptyChildren;
			}
		});
	}

	protected override void LoadAttributes() { }

	protected override void LoadIcon() {
		if (IsVirtual) {
			return;
		}
		if (driveName != null) {
			Icon = IconHelper.GetDriveThumbnail(driveName);
			return;
		}
		if (zipPath != null) {
			// 与 ZipFolderItem 共用同一套判定（根条目 .zip 图标 / 文件夹 / 空文件夹）
			Icon = GetZipEntryIcon(relativePath == string.Empty, HasChildren());
		} else if (HasChildren()) {
			Icon = IconHelper.FolderDrawingImage;
		} else {
			Icon = IconHelper.EmptyFolderDrawingImage;
		}
	}

	public FolderOnlyItem Parent { get; }

	/// <summary>
	/// 枚举之前，先把这个设为<see cref="LoadingChildren"/>，枚举完成后如数量大于1，设为<see cref="actualChildren"/>
	/// </summary>
	public IList<FolderOnlyItem>? Children {
		get => children;
		set {
			// ReSharper disable once PossibleUnintendedReferenceComparison
			if (children != value) {
				children = value;
				OnPropertyChanged();
			}
		}
	}

	private IList<FolderOnlyItem>? children;

	/// <summary>
	/// 真正存储Children的列表
	/// </summary>
	private ConcurrentObservableCollection<FolderOnlyItem>? actualChildren;

	private readonly object actualChildrenLock = new();

	/// <summary>
	/// 保证 actualChildren 只被创建一次。
	/// v1.2.9：B4A-50 —— 原实现有 3 处创建点（构造后的 InitializeChildren 后台任务、展开时的 IsExpanded、
	/// 主页的 UpdateDriveChildren）各自判空后 new：后台初始化与 UI 展开并发时可能各建一份，
	/// 后挂到 Children 的那份才可见，另一份的 Add 结果被静默丢弃（偶发子项丢失、重展自愈）。
	/// 引用读取本身是原子的，仅创建需要互斥，故用锁保证单次创建
	/// </summary>
	private ConcurrentObservableCollection<FolderOnlyItem> EnsureActualChildren() {
		lock (actualChildrenLock) {
			return actualChildren ??= new ConcurrentObservableCollection<FolderOnlyItem>();
		}
	}

	public bool IsExpanded {
		get => isExpanded;
		set {
			if (isExpanded != value) {
				isExpanded = value;
				OnPropertyChanged();
				if (value) {
					// ReSharper disable once PossibleUnintendedReferenceComparison
					if (this == Home) {
						UpdateDriveChildren();
						return;
					}

					ResetCancellation();
					Children = LoadingChildren;
					var children = EnsureActualChildren();  // v1.2.9：B4A-50 —— 单次创建（并发展开/后台初始化不再各建一份）
					children.Clear();

					var token = cts.Token;
					Task.Run(() => {
						try {
							if (zipPath != null && relativePath != null) {
								var showHidden = Settings.Current[Settings.CommonSettings.ShowHiddenFilesAndFolders].AsBoolean();
								var showSystem = Settings.Current[Settings.CommonSettings.ShowProtectedSystemFilesAndFolders].AsBoolean();

								// v1.2.9：B4A-48 —— 编码统一走 FileUtils.ZipEntryEncoding：UTF-8 标志条目仍按标志解码，
								// 无标志条目回退 GBK（实验证实标志优先；原硬编码与另两处 zip 打开点不一致）
								using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Read, FileUtils.ZipEntryEncoding);
								// v1.4.7（PF-013）：前缀提循环外（原每条目重算一次 relativePath.Replace）
								var slashRelativePath = relativePath.Replace('\\', '/');
								if (slashRelativePath.Length > 0 && !slashRelativePath.EndsWith('/')) {
									slashRelativePath += '/';
								}
								// v1.4.7（PF-013）：子目录去重改字典（原 children.All(...) 每条目 O(F) 线性扫描 + Path.GetFileName）
								var folderMap = new Dictionary<string, FolderOnlyItem>(StringComparer.OrdinalIgnoreCase);
								foreach (var entry in archive.Entries) {
									if (token.IsCancellationRequested) {
										return;
									}
									var entryName = entry.FullName;
									if (entryName.Length <= slashRelativePath.Length || !entryName.StartsWith(slashRelativePath, StringComparison.Ordinal)) {
										continue;
									}
									// v1.4.7（PF-044）：隐藏/系统属性过滤与 ZipFolderItem 共用 ZipEntryFilter
									if (ZipEntryFilter.IsExcluded(entry, showHidden, showSystem)) {
										continue;
									}
									var indexOfSlash = entryName.IndexOf('/', relativePath.Length + 1);
									if (indexOfSlash != -1) {
										var folderName = entryName[relativePath.Length..indexOfSlash].TrimStart('/');
										// v1.4.7（PF-013）：由条目名直接推导"该子目录是否有子项"（与 ZipFolderItem 同判据：
										// 斜杠后还有内容即非空），传给子项避免其 LoadIcon/初始化再开包全扫
										var hasChildEntries = entryName.Length > indexOfSlash + 1;
										if (folderMap.TryGetValue(folderName, out var existingFolder)) {
											if (hasChildEntries && existingFolder.hasChildren != true) {
												existingFolder.hasChildren = true;   // 后到的条目证明该目录非空
												existingFolder.Children = LoadingChildren;   // 补占位子项（与原后台 HasChildren 结论一致）
												existingFolder.EnsureActualChildren();
											}
										} else {
											var folder = new FolderOnlyItem(zipPath, Path.Combine(relativePath, folderName), this, hasChildEntries);
											folderMap[folderName] = folder;
											children.Add(folder);
										}
									}
								}
							} else {
								foreach (var folderOnlyItem in new FolderOnlyItemEnumerator(FullPath, this)) {
									if (token.IsCancellationRequested) {
										return;
									}
									children.Add(folderOnlyItem);
								}
							}
						} catch {
							// 忽略错误，不添加
						}
						// v1.2.9：B4A-49 —— 折叠会取消本轮枚举（见折叠分支）：取消后不得再落 Children，
						// 否则任务收尾把子项挂回折叠节点（表现为折叠后自己重新长出）
						if (token.IsCancellationRequested) {
							return;
						}
						if (children.Count > 0) {
							Children = children;
							foreach (var item in children) {
								if (token.IsCancellationRequested) {
									return;
								}
								item.LoadIcon();
							}
						} else {
							Children = EmptyChildren;
						}
					}, token);
				} else if (actualChildren != null && this != Home) {
					// v1.2.9：B4A-49 —— 折叠时同样取消在途枚举：原实现只 Clear，后台任务完成后
					// 仍会执行 "Children = children" 把子项挂回来；ResetCancellation 同时替换并释放旧 CTS
					ResetCancellation();
					actualChildren.Clear();  // 释放内存
				}
			}
		}
	}

	private bool isExpanded;

	public bool IsEnabled { get; } = true;

	/// <summary>
	/// 覆盖基类的 IsSelected：侧边栏树不支持选中（读取恒为 false），
	/// setter 忽略传入值只为触发一次通知（父项展开/折叠时树控件会写该属性）。
	/// 名字不能改：改了会牵动 XAML 绑定。原实现用 new 隐藏基类属性——通过基类引用访问时会读写基类字段
	/// （读到 true）而通过本类引用读恒为 false，两套状态互相矛盾；基类属性已声明为 virtual，故改为 override
	/// </summary>
	public override bool IsSelected {
		get => false;
		// ReSharper disable once ValueParameterNotUsed
		set => OnPropertyChanged();
	}

	public void UpdateDriveChildren() {
		ResetCancellation();
		var token = cts.Token;
		Task.Run(() => {
			try {
				Children = LoadingChildren;
				var children = EnsureActualChildren();  // v1.2.9：B4A-50 —— 与其余两处创建点共用同一份集合
				children.Clear();
				foreach (var driveInfo in DriveInfo.GetDrives()) {
					if (token.IsCancellationRequested) {
						return;
					}
					children.Add(new FolderOnlyItem(driveInfo));
				}
				Children = children;
			} catch (Exception) {
				// 驱动器枚举异常（如移除的移动设备）：保持 LoadingChildren，不中断 UI
			}
		}, token);
	}
}