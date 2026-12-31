using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ExplorerX.Command;
using ExplorerX.Database;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Models;
using ExplorerX.Models.Enums;
using ExplorerX.Services;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using ExplorerX.Utils.Collections;
using ExplorerX.Views;
using ExplorerX.Views.Controls;
using ExplorerX.Win32;
using static ExplorerX.Models.FileListViewItem;
using static ExplorerX.Views.Controls.FileListView;
using Hc = HandyControl.Controls;

namespace ExplorerX.ViewModels;

/// <summary>
/// 对应一个Tab
/// </summary>
public class FileTabViewModel : NotifyPropertyChangedBase, IDisposable {
	private FileTabControl ownerTabControl = null!;

	/// <summary>
	/// 标签所属的窗格。v1.4.7（PF-001）：改为可写——标签被分屏/拖到别的 TabControl/移窗后由
	/// FileTabControl 在 TabItems.CollectionChanged(Add) 中回填（原为构造期 get-only 快照，移动后
	/// 依赖它的命令（TabControlProvider）/对话框 Owner / 绑定仍指向旧窗格）；变更时联动通知派生属性 OwnerWindow
	/// </summary>
	public FileTabControl OwnerTabControl {
		get => ownerTabControl;
		internal set {
			if (ReferenceEquals(ownerTabControl, value)) {
				return;
			}
			ownerTabControl = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(OwnerWindow));
		}
	}

	public MainWindow OwnerWindow => OwnerTabControl.MainWindow;

	public FileListView? FileListView { get; set; }

	/// <summary>
	/// 当前路径文件夹
	/// </summary>
	public FolderItem Folder { get; private set; } = HomeFolderItem.Singleton;

	/// <summary>
	/// 当前的路径，如果是首页，就是null
	/// </summary>
	public string FullPath => Folder.FullPath;

	/// <summary>
	/// 标签页 ToolTip（v1.2.0）：显示完整路径，用于区分"名称相同但路径不同"的多个标签
	/// （如 C:\a\软件 与 D:\b\软件 都显示为"软件"）。
	/// 特殊文件夹（如主页）的 FullPath 是 "$Home" 之类的内部标记，此时显示名称。
	/// </summary>
	public string TabToolTip => Folder.FullPath.StartsWith('$') ? Folder.DisplayText : Folder.FullPath;

	public FileView FileView { get; } = new() { StageChangeEnabled = true };

	public PathType PathType {
		get => FileView.PathType;
		private set => FileView.PathType = value;
	}

	/// <summary>
	/// 排序依据
	/// </summary>
	public DetailListType SortBy {
		get => FileView.SortBy;
		private set => FileView.SortBy = value;
	}

	/// <summary>
	/// 升序排列
	/// </summary>
	public bool IsAscending {
		get => FileView.IsAscending;
		set => FileView.IsAscending = value;
	}

	/// <summary>
	/// 分组依据
	/// </summary>
	public DetailListType? GroupBy {
		get => FileView.GroupBy;
		private set => FileView.GroupBy = value;
	}

	public Size ItemSize {
		get => FileView.ItemSize;
		set => FileView.ItemSize = value;
	}

	public FileViewType FileViewType {
		get => FileView.FileViewType;
		private set => FileView.FileViewType = value;
	}

	public List<DetailList>? DetailLists {
		get => FileView.DetailLists;
		private set => FileView.DetailLists = value;
	}

	/// <summary>
	/// 当前文件夹内的文件列表
	/// v1.4.7（PF-010）：带 FullPath 忽略大小写比较器——itemSet 以路径为键 O(1) 判重/命中
	/// （watcher 单事件的 AddIfNotExists/Replace 不再 O(N) 全表扫描）
	/// </summary>
	public ConcurrentObservableCollection<FileListViewItem> Items { get; } = new(Application.Current.Dispatcher, FullPathIgnoreCaseComparer.Instance) { UseHashSet = true };

	/// <summary>v1.4.7（PF-010）：Items 的判重比较器——按 FullPath 忽略大小写（NTFS 语义）</summary>
	private sealed class FullPathIgnoreCaseComparer : IEqualityComparer<FileListViewItem> {
		public static readonly FullPathIgnoreCaseComparer Instance = new();

		public bool Equals(FileListViewItem? x, FileListViewItem? y) {
			if (ReferenceEquals(x, y)) {
				return true;
			}
			return x is not null && y is not null && string.Equals(x.FullPath, y.FullPath, StringComparison.OrdinalIgnoreCase);
		}

		public int GetHashCode(FileListViewItem obj) {
			return StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FullPath ?? string.Empty);
		}
	}

	/// <summary>
	/// FullPath → 列表项索引（搁置项 2）：watcher 事件处理原为对 Items.OfType&lt;FileSystemItem&gt;() 的
	/// 逐事件 O(N) 线性扫描（万项目录 + 解压风暴时每事件一次全表比较），改为字典 O(1) 命中。
	/// 键比较 OrdinalIgnoreCase（NTFS 不区分大小写）；FileListViewItem.FullPath 为 init-only（不可变），
	/// 不存在"项在集合中但键悄然变化"的失配。所有 Items 的增删改路径必须同步维护本字典
	/// （UI 线程与 watcher 线程并发访问，统一经下方 ItemIndex* 助手在 itemIndexLock 内操作）
	/// </summary>
	private readonly Dictionary<string, FileSystemItem> itemIndex = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// watcher 触发的 item.Refresh 节流表（B1-01）：FileSystemItem → 上次刷新时刻（Environment.TickCount64）。
	/// 大文件复制/写入时 Changed 事件高频重复，原实现每事件一次 Task.Run（线程池任务级无合并，
	/// watcherDirty 只合并"处理中"的事件）；时间窗内的重复刷新直接跳过
	/// </summary>
	private readonly Dictionary<FileSystemItem, long> lastItemRefreshTicks = new();

	/// <summary>索引与节流表的专用锁（两者跨线程访问，且需与清除操作成对维护）</summary>
	private readonly object itemIndexLock = new();

	private void ItemIndexClear() {
		lock (itemIndexLock) {
			itemIndex.Clear();
			lastItemRefreshTicks.Clear();
		}
	}

	private void ItemIndexAdd(FileListViewItem item) {
		if (item is not FileSystemItem fsi) {
			return;
		}
		lock (itemIndexLock) {
			itemIndex[fsi.FullPath] = fsi;
			lastItemRefreshTicks.Remove(fsi);  // 新项（含替换后的重建项）不继承旧项的节流窗口
		}
	}

	private void ItemIndexAddRange(IEnumerable<FileListViewItem> items) {
		lock (itemIndexLock) {
			foreach (var item in items) {
				if (item is FileSystemItem fsi) {
					itemIndex[fsi.FullPath] = fsi;
				}
			}
		}
	}

	/// <summary>
	/// 对象式移除：仅当索引仍指向被移除的项时才删条目（防止把"同路径的新项"误删——
	/// 改名替换、目录重载等场景中同一路径可能已指向新对象）
	/// </summary>
	private void ItemIndexRemove(FileListViewItem item) {
		if (item is not FileSystemItem fsi) {
			return;
		}
		lock (itemIndexLock) {
			if (itemIndex.TryGetValue(fsi.FullPath, out var current) && ReferenceEquals(current, fsi)) {
				itemIndex.Remove(fsi.FullPath);
			}
			lastItemRefreshTicks.Remove(fsi);
		}
	}

	private FileSystemItem? ItemIndexLookup(string path) {
		lock (itemIndexLock) {
			return itemIndex.TryGetValue(path, out var item) ? item : null;
		}
	}

	/// <summary>Refresh 节流窗口（毫秒）：同一项在该窗口内的 watcher 重复刷新合并为一次（B1-01）</summary>
	private const int ItemRefreshThrottleMs = 200;

	/// <summary>
	/// watcher 触发的项刷新（B1-01）：窗口内的重复请求跳过；实际刷新仍在后台线程执行（Refresh 内部已隔离异常）。
	/// 刷新目的只是让界面显示最新的尺寸/修改时间，合并 200ms 对用户无感
	/// </summary>
	private void RefreshItemThrottled(FileSystemItem item) {
		var now = Environment.TickCount64;
		lock (itemIndexLock) {
			if (lastItemRefreshTicks.TryGetValue(item, out var last) && now - last < ItemRefreshThrottleMs) {
				return;
			}
			lastItemRefreshTicks[item] = now;
		}
		Task.Run(item.Refresh);
	}

	/// <summary>
	/// 当前文件夹是否在加载
	/// </summary>
	public bool IsLoading {
		get => isLoading;
		set {
			if (isLoading != value) {
				isLoading = value;
				OnPropertyChanged();
			}
		}
	}

	private bool isLoading;

	/// <summary>
	/// 预览窗格是否打开（工具栏"预览"按钮切换）
	/// </summary>
	public bool IsPreviewPaneOpen {
		get => isPreviewPaneOpen;
		set {
			if (isPreviewPaneOpen != value) {
				isPreviewPaneOpen = value;
				OnPropertyChanged();
				PreviewRequested?.Invoke();  // 打开时立即刷新预览内容
			}
		}
	}

	private bool isPreviewPaneOpen;

	/// <summary>
	/// 预览窗格宽度（可拖动分隔条调整）
	/// </summary>
	public double PreviewPaneWidth {
		get => previewPaneWidth;
		set {
			// 限幅：过窄无法显示内容，过宽会挤占文件列表
			var clamped = Math.Clamp(value, 200, 800);
			if (Math.Abs(previewPaneWidth - clamped) > 0.5) {
				previewPaneWidth = clamped;
				OnPropertyChanged();
			}
		}
	}

	private double previewPaneWidth = 320;

	/// <summary>
	/// 切换预览窗格开关
	/// </summary>
	public SimpleCommand TogglePreviewPaneCommand { get; }

	/// <summary>
	/// 请求刷新预览（由视图订阅：开关切换、选中项变化时触发）
	/// </summary>
	public event Action? PreviewRequested;

	/// <summary>预览防抖定时器（250ms）：方向键连扫文件时只在停稳后加载一次</summary>
	private System.Timers.Timer? previewDebounceTimer;

	/// <summary>预览防抖窗口（用户确认 250ms）</summary>
	private const int PreviewDebounceMs = 250;

	/// <summary>
	/// 通知视图刷新预览内容（选中项变化时由视图调用）。
	/// v1.2.14：加 250ms 防抖——键盘↓连续扫过 20 个文件时，旧实现逐个发起预览
	/// （每次都可能触发 COM 激活/缩略图解码，UI 线程抖动）；防抖后只在停稳 250ms
	/// 后加载最终选中项，交互不闪屏、CPU 占用骤降。
	/// 直接调用 PreviewRequested?.Invoke 的旧路径（面板开关等）不经此处，不受影响。
	/// </summary>
	public void RequestPreviewUpdate() {
		if (!IsPreviewPaneOpen) {
			return;
		}
		if (previewDebounceTimer == null) {
			previewDebounceTimer = new System.Timers.Timer(PreviewDebounceMs) { AutoReset = false };
			previewDebounceTimer.Elapsed += (_, _) => {
				// Timer 回调在线程池线程：回 UI 线程再触发视图刷新
				Application.Current?.Dispatcher.BeginInvoke(() => PreviewRequested?.Invoke());
			};
		}
		previewDebounceTimer.Stop();
		previewDebounceTimer.Start();
	}

	/// <summary>
	/// 标签页是否已固定。固定的标签始终排在最左侧、以窄条显示，且不会被"关闭其他标签"关闭。
	/// </summary>
	public bool IsPinned {
		get => isPinned;
		set {
			if (isPinned != value) {
				isPinned = value;
				OnPropertyChanged();
				// 取消固定时若处于休眠状态，先唤醒（用户需要看到内容）
				if (!value && IsSleeping) {
					_ = WakeUpAsync();
				}
			}
		}
	}

	private bool isPinned;

	/// <summary>
	/// 标签页是否处于休眠状态（已释放目录内容与文件监控以节省资源）。
	/// 休眠的标签在重新激活时会自动重新加载。
	/// </summary>
	public bool IsSleeping {
		get => isSleeping;
		private set {
			if (isSleeping != value) {
				isSleeping = value;
				OnPropertyChanged();
			}
		}
	}

	private bool isSleeping;

	/// <summary>
	/// 最后激活时间（用于休眠判定）
	/// </summary>
	public DateTime LastActiveTime { get; set; } = DateTime.Now;

	/// <summary>
	/// 进入休眠：释放目录内容与文件监控，以节省内存和系统句柄。
	/// 仅在标签已固定、且处于非活动状态时由调度器调用（内容将在重新激活时自动重新加载）。
	/// </summary>
	public void Sleep() {
		if (IsSleeping || IsLoading || Items.Count == 0) {
			return;
		}
		watcher.Enabled = false;  // 释放文件系统监控句柄
		SelectedItems.Clear();    // 释放选中项引用
		Items.Clear();            // 释放文件项列表（内存占用大头，含图标缓存引用）
		ItemIndexClear();         // v1.2.9（搁置项 2）：列表已清空，索引与节流表同步清空
		IsSleeping = true;
		// 选中项已清空：同步刷新"已选中 N 项 / 合计大小"等提示，否则界面仍显示休眠前的选中统计。
		// Sleep 由 UI 线程的休眠检查定时器调用，可直接更新绑定属性
		UpdateFileUI();
		App.Log("[Sleep] 标签已休眠: " + (PathType == PathType.Home ? "(主页)" : FullPath));
	}

	/// <summary>
	/// 唤醒：重新加载目录内容（标签已被关闭时不会执行）
	/// </summary>
	public async Task WakeUpAsync() {
		if (!IsSleeping) {
			return;
		}
		IsSleeping = false;
		App.Log("[Sleep] 标签唤醒: " + (PathType == PathType.Home ? "(主页)" : FullPath));
		try {
			await LoadDirectoryAsync(PathType == PathType.Home ? null : FullPath, false);
		} catch (Exception e) {
			App.Log("[Sleep] 唤醒失败: " + e.Message);
		}
	}

	public HashSet<FileListViewItem> SelectedItems { get; } = new();

	public bool CanGoBack => nextHistoryIndex > 1;

	public SimpleCommand GoBackCommand { get; }

	public string? GoBackButtonToolTip => CanGoBack ? string.Format("GoBackTo...".L(), historyEntries[nextHistoryIndex - 2].DisplayText) : null;

	public bool CanGoForward => nextHistoryIndex < historyCount;

	public SimpleCommand GoForwardCommand { get; }

	public string? GoForwardButtonToolTip => CanGoForward ? string.Format("GoForwardTo...".L(), historyEntries[nextHistoryIndex].DisplayText) : null;

	/// <summary>
	/// 导航历史快照（路径 + 显示文本，搁置项 1）。按 nextHistoryIndex 维护游标（见 AddHistory）。
	/// 原实现直接存 Folder 对象引用：zip 内导航后旧 Folder 会被 Dispose（共享的 ZipArchive 被释放），
	/// 历史项成为"已释放对象"——返回/前进或提示文案一旦复用这些对象（尤其是重新枚举已释放的压缩包流），
	/// 就会命中 ObjectDisposedException。现所有导航判定与回退只读本快照：
	/// GoBack/GoForward/ErrorGoBack 一律用快照路径重新 ParsePath 后再导航，不再触碰历史对象。
	/// v0.2：历史下拉按钮已按用户要求删除，本快照是导航历史的唯一数据源。
	/// </summary>
	private readonly List<(string FullPath, string DisplayText)> historyEntries = new();

	public bool CanGoToUpperLevel => PathType != PathType.Home;

	public SimpleCommand GoToUpperLevelCommand { get; }

	public string? GoToUpperLevelButtonToolTip {
		get {
			if (!CanGoToUpperLevel) {
				return null;
			}
			return string.Format("GoUpTo...".L(), ParentFolderName);
		}
	}

	private string? ParentFolderName {
		get {
			switch (Folder) {
			case HomeFolderItem:
				return null;
			case DiskDriveItem:
				return "ThisPC".L();
			default:
				var path = Path.GetDirectoryName(FullPath)!;
				if (path.Length <= 3) {
					return path;
				}
				return Path.GetFileName(path);
			}
		}
	}

	public bool IsItemSelected => SelectedItems.Count > 0;

	public bool CanDeleteOrCut => IsItemSelected && SelectedItems.All(static i => i is FileSystemItem);

	/// <summary>
	/// 文件项的Command
	/// </summary>
	public FileItemCommand FileItemCommand { get; }

	/// <summary>
	/// 创建文件或文件夹
	/// </summary>
	public SimpleCommand CreateCommand { get; }

	/// <summary>
	/// 改变文件视图模式
	/// </summary>
	public SimpleCommand SwitchViewCommand { get; }

	/// <summary>
	/// 把当前文件夹的视图设置应用为"全局默认"，并清除各文件夹的独立记录（v1.2.20 C4，方案 A）。
	/// 语义：点一下 = 全盘统一；之后在某文件夹再改视图，会在该目录重新生成独立记录（回到按文件夹记忆）。
	/// </summary>
	public SimpleCommand ApplyViewToAllFoldersCommand { get; }

	public SimpleCommand ItemDoubleClickedCommand { get; }

	public bool CanPaste {
		get => canPaste && !Folder.IsReadonly;
		private set {
			if (canPaste != value) {
				canPaste = value;
				OnPropertyChanged();
			}
		}
	}

	private bool canPaste;

	public Visibility SelectedFileItemsCountVisibility => SelectedItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

	public int SelectedFileItemsCount => SelectedItems.Count;

	public string? SelectedFileItemsSizeText { get; private set; }

	/// <summary>
	/// 选中项合计大小；-1 表示"无法统计"（没有选中项，或选中了文件夹需另外递归计算）。
	/// 注意：这里每次访问都遍历选中集，未做缓存——选中集变化频繁（选择/删除/休眠都会改），
	/// 缓存失效判定比重算更贵，且调用点只有 UpdateFileUI 一处（选中变化时才触发）
	/// </summary>
	public long SelectedFilesSize {
		get {
			if (SelectedItems.Count == 0) {
				return -1L;
			}
			var size = 0L;
			var hasFile = false;
			foreach (var item in SelectedItems) {
				// v1.2.19（G4）：文件夹不参与大小统计，但不再使整体统计失效——
				// 混合选择（文件+文件夹）显示文件部分合计；纯文件夹选择维持"不显示"（返回 -1）
				if (item.IsFolder) {
					continue;
				}
				size += item.FileSize;
				hasFile = true;
			}
			return hasFile ? size : -1L;
		}
	}

	private int nextHistoryIndex, historyCount;

	private readonly ThreadedFileSystemWatcher watcher;

	private readonly Dispatcher dispatcher;

	private CancellationTokenSource cts = new();

	private readonly LoadDetailsOptions loadDetailsOptions = new();

	/// <summary>
	/// 给FileTabItem使用
	/// </summary>
	internal bool PlayTabAnimation = true;

	private readonly ILoggerService logger;

	public FileTabViewModel(FileTabControl ownerTabControl) {
		OwnerTabControl = ownerTabControl;
		logger = Service.Resolve<ILoggerService>();

		GoBackCommand = new SimpleCommand(GoBackAsync);
		GoForwardCommand = new SimpleCommand(GoForwardAsync);
		GoToUpperLevelCommand = new SimpleCommand(GoToUpperLevelAsync);
		FileItemCommand = new FileItemCommand {
			TabControlProvider = () => OwnerTabControl,
			SelectedItemsProvider = () => SelectedItems
		};
		CreateCommand = new SimpleCommand(OnCreate);
		SwitchViewCommand = new SimpleCommand(OnSwitchView);
		ApplyViewToAllFoldersCommand = new SimpleCommand(OnApplyViewToAllFolders);
		TogglePreviewPaneCommand = new SimpleCommand(() => IsPreviewPaneOpen = !IsPreviewPaneOpen);
		ItemDoubleClickedCommand = new SimpleCommand(FileListViewItem_OnDoubleClicked);

		dispatcher = Application.Current.Dispatcher;

		watcher = new ThreadedFileSystemWatcher {
			NotifyFilter = NotifyFilters.CreationTime | NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
		};
		watcher.Changed += Watcher_OnChanged;
		watcher.Error += Watcher_OnError;

		DataObjectContent.ClipboardChanged += OnClipboardChanged;
		// v1.2.29（用户反馈修复）：订阅后主动读一次剪贴板状态——否则新建标签页/窗口在收到首次
		// 剪贴板变化通知之前 CanPaste 恒为 false（粘贴按钮置灰、右键无粘贴项）。
		// v1.4.7（PF-036）：改排到 Dispatcher 空闲（ApplicationIdle）执行——原实现构造器内**同步**读剪贴板
		// （OLE 跨进程读取；剪贴板被占用时 WPF 内置重试 + HandleClipboardChanged 的 Sleep(20)×2，
		// 最坏 0.1–1s UI 卡顿，且每个新标签/新窗口构造时都付一次）。
		// 空闲回调在首帧之后立即执行，CanPaste 很快被补齐；期间真实的剪贴板变化事件照常触发 OnClipboardChanged。
		_ = dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, static () => DataObjectContent.HandleClipboardChanged());
	}

	private void OnCreate(object? param) {
		if (PathType == PathType.Home) {
			return;
		}
		if (param is CreateFileItem item) {
			try {
				var fileName = item.GetCreateName(FullPath);
				// v1.2.12：改为"先按默认名创建 → 立即进入内联编辑"（Windows 行为）——
				// 旧流程是弹窗先输入名字再创建（取消弹窗 = 放弃创建）；现在 Esc 只放弃改名，
				// 条目保留默认名（与资源管理器一致）
				if (item.Create(FullPath, fileName)) {
					var newItem = AddSingleItem(fileName);
					if (newItem == null) {
						return;
					}
					newItem.IsSelected = true;
					FileListView?.ScrollIntoView(newItem);
					// v1.4.3（用户反馈修复）：新建后自动进入内联重命名，但**不能在本同步调用栈内 BeginRename**——
					// 调用链来自右键菜单/工具栏下拉的菜单项点击，随后菜单关闭会把键盘焦点恢复到列表，
					// 同步进入的编辑框随即被"失焦即提交"（OnEditorLostFocus）关闭（名字未变 = 无操作），
					// 表现为"新建完成后没有进入重命名编辑态"。
					// ContextIdle 优先级低于 Input：回调保证在"菜单关闭 → 焦点恢复 → 容器布局"全部
					// 完成之后执行，此时进入编辑，焦点不会再被菜单收尾抢走。
					// 回调内校验新项仍在集合中：若期间发生导航/刷新（新项被移除）则放弃，
					// 避免把编辑态挂到已失效的项上。
					dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => {
						if (!Items.Contains(newItem)) {
							return;
						}
						BeginRename(newItem);
						// 双保险：容器已生成时由本方法补焦点；容器未生成（虚拟化延迟）时
						// FileNameCell 的 IsRenaming 可见性回调会在容器生成时自行聚焦
						FileListView?.EnsureRenameEditorFocus();
					});
				} else {
					Hc.MessageBox.Error("", "CannotCreate".L());
				}
			} catch (Exception e) {
				// 记录完整堆栈到日志（Logs 目录），排障不再只靠对话框消息
				Service.Resolve<ILoggerService>().Exception(e);
				Hc.MessageBox.Error(e.Message, "CannotCreate".L());
			}
		}
	}

	/// <summary>
	/// 添加单个项目，这将会验证文件是否存在，之后将其添加，这在创建新文件时很有用
	/// </summary>
	/// <param name="name">文件或文件夹名，不包含路径</param>
	/// <param name="updateFolderUI">v1.4.7（PF-031）：批量添加（如拖放/粘贴后 SelectItems）时可传 false，
	/// 由调用方在循环结束统一刷新一次，避免每项 7 次 PropertyChanged</param>
	/// <returns>成功返回添加的项（已存在时返回已有项），失败返回null</returns>
	public FileListViewItem? AddSingleItem(string name, bool updateFolderUI = true) {
		if (Folder is HomeFolderItem) {
			return null;
		}
		var fullPath = Path.Combine(FullPath, name);
		// 快路径：列表中已有同路径项（含 watcher 抢先添加的情况）直接复用。
		// v1.4.7（PF-031）：改走 itemIndex 字典 O(1) 命中（原为 foreach Items 线性扫描——
		// 批量粘贴 500 项到 2 万项目录 = 千万次 OrdinalIgnoreCase 比较）；
		// 未命中不能就此认定"不存在"——与 watcher Created 分支并发时，
		// "查重通过 → 添加"之间仍有窗口，必须由下面的 AddIfNotExists 在集合锁内原子完成
		if (ItemIndexLookup(fullPath) is { } existing) {
			return existing;
		}
		FileListViewItem item;
		if (File.Exists(fullPath)) {
			item = new FileItem(new FileInfo(fullPath), loadDetailsOptions);
		} else if (Directory.Exists(fullPath)) {
			item = new FolderItem(new DirectoryInfo(fullPath), loadDetailsOptions);
		} else {
			return null;
		}
		// 锁内原子"查重+添加"（B1-11）：原先"无锁遍历查重 → Items.Add"两段式，
		// 与 watcher Created 分支并发时可能各自通过查重、各添加一份 →
		// 源列表出现两个 FullPath 相同的幽灵条目（视图去重后暂时不可见，
		// 但删除只 Remove 一次，残留项会参与排序/分组/计数）
		// v1.4.7（PF-010）：按 FullPath 比较器 O(1) 原子"查重+添加"（原为 O(N) 谓词扫描）
		var result = Items.AddIfNotExists(item);
		ItemIndexAdd(result);  // v1.2.9（搁置项 2）：索引同步（新建或已存在的同路径项）
		if (updateFolderUI) {
			UpdateFolderUI();
		}
		return result;
	}

	/// <summary>
	/// v1.4.7（PF-031）：供批量操作（SelectItems）在循环结束后统一刷新文件夹相关 UI（原每项刷 7 个属性）
	/// </summary>
	public void RefreshFolderUI() {
		UpdateFolderUI();
	}

	public void StartRename(string? fileName) {
		if (fileName == null) {
			return;
		}
		var item = Items.FirstOrDefault(item => item.Name == fileName);
		if (item == null) {
			if ((item = AddSingleItem(fileName)) == null) {
				return;
			}
		}
		StartRename(item);
	}

	/// <summary>
	/// v1.2.12：当前处于内联编辑态的文件项（无则为 null）。
	/// 用于"同时只允许一个编辑框"约束，以及滚动/视图切换时的自动提交
	/// </summary>
	private FileListViewItem? renamingItem;

	/// <summary>
	/// v1.2.12：当前处于内联编辑态的文件项（只读暴露，供 FileListView 的 F2 与滚动提交判断）
	/// </summary>
	public FileListViewItem? RenamingItem => renamingItem;

	/// <summary>
	/// 启动重命名（v1.2.12：由弹窗改为内联编辑——Windows 内置风格）
	/// </summary>
	public void StartRename(FileListViewItem item) {
		FileListView?.ScrollIntoView(item);
		item.IsSelected = true;
		BeginRename(item);
	}

	/// <summary>
	/// v1.2.12：进入内联编辑态——名称单元格（FileNameCell）切换为输入框，
	/// 并计算进入时的选中范围（文件夹/无扩展名全选，文件只选主名部分，Windows 行为）。
	/// 若已有正在编辑的项，先提交它
	/// </summary>
	public void BeginRename(FileListViewItem item) {
		if (ReferenceEquals(renamingItem, item)) {
			return;  // 已在编辑该项：重复触发（如慢双击的第二拍）忽略，不做重新聚焦
		}
		if (renamingItem != null) {
			CommitRename(renamingItem);
		}
		var originalName = item.GetRenameName();
		if (originalName == null) {
			return;  // 该项不支持重命名（如未就绪的驱动器、特殊项）
		}
		item.RenameText = originalName;
		// 选中范围：文件夹全选；文件选中主名部分（不含扩展名）。
		// 点号在开头（".gitignore"）或不存在 → 无扩展名语义 → 全选
		var dotIndex = originalName.LastIndexOf('.');
		item.RenameSelectLength = item.IsFolder || dotIndex <= 0 ? -1 : dotIndex;
		item.IsRenaming = true;
		renamingItem = item;
	}

	/// <summary>
	/// v1.2.12：提交内联编辑（Enter / 失焦 / 滚动 / 视图切换触发）。
	/// 幂等：编辑已结束时直接返回。空名或与原值相同视为放弃
	/// （Windows 行为：清空文件名后回车 → 恢复原名）
	/// </summary>
	public void CommitRename(FileListViewItem item) {
		if (!item.IsRenaming) {
			return;
		}
		item.IsRenaming = false;
		if (ReferenceEquals(renamingItem, item)) {
			renamingItem = null;
		}
		var newName = item.RenameText?.Trim();
		var originalName = item.GetRenameName();
		item.RenameText = null;
		if (originalName == null || string.IsNullOrEmpty(newName) || newName == originalName) {
			return;  // 无变化 / 空名 / 项当前不可重命名：不改动文件系统
		}
		try {
			// v1.3.0（P0 修复）：Rename 曾有三条"静默不改文件系统"的路径：
			//   ① 文件名为空白  ② 非法/保留文件名（原实现把错误原因用 out _ 丢弃）
			//   ③ 内部"确认更改扩展名"对话框被取消
			// 原实现在这三种情况下仍无条件 Items.Remove → 文件从列表消失（磁盘还在），
			// 用户误以为文件丢失，必须刷新才恢复。
			// 只有重命名成功且新路径确实存在，才移除旧条目。
			var directory = Path.GetDirectoryName(item.FullPath);
			// An extension-change prompt can be canceled even if a different file already
			// exists at the requested destination. Existence alone is not proof of success.
			if (!item.Rename(newName)) {
				return;
			}
			if (string.IsNullOrEmpty(directory)) {
				Items.Remove(item);
				ItemIndexRemove(item);
			} else {
				var renamedPath = Path.Combine(directory, newName);
				if (File.Exists(renamedPath) || Directory.Exists(renamedPath)) {
					Items.Remove(item);
					ItemIndexRemove(item);  // 旧路径条目移除；新条目由 watcher 的 Renamed 分支加入
				} else {
					App.Log("[Rename] 改名未生效（已取消或文件名非法），保留条目: "
						+ item.FullPath + " → " + newName);
				}
			}
		} catch (Exception e) {
			ContentDialog.Error(e.Message, null, OwnerWindow);
		}
	}

	/// <summary>
	/// v1.2.12：取消内联编辑（Esc）——不触碰文件系统
	/// </summary>
	public void CancelRename(FileListViewItem item) {
		if (!item.IsRenaming) {
			return;
		}
		item.IsRenaming = false;
		item.RenameText = null;
		if (ReferenceEquals(renamingItem, item)) {
			renamingItem = null;
		}
	}

	private async void OnSwitchView(object? e) {
		// v1.4.7（F-015）：async void 事件处理器必须自带异常边界——SwitchViewType 内任何异常
		// （模板重建/写库/缩略图）都会直达 DispatcherUnhandledException（App 设 Handled=false）→ 进程终止
		try {
			if (e is ViewSortGroup type) {
				await SwitchViewType(type);
			}
		} catch (Exception ex) {
			App.Log("[View] 切换视图失败: " + ex);
		}
	}

	/// <summary>
	/// 切换视图时，有的要使用大图标，有的要使用小图标，所以要运行一个Task去更改，取消这个来中断Task
	/// </summary>
	private CancellationTokenSource? switchIconCts;

	public async Task SwitchViewType(ViewSortGroup type) {
		switch (type) {
		case ViewSortGroup.GiantIcons:  // 超大图标（v1.2.0 补充：原缺失此分支，枚举存在但无实现）
			FileViewType = FileViewType.Icons;
			ItemSize = new Size(260d, 320d);
			break;
		case ViewSortGroup.LargeIcons:  // 大图标
			FileViewType = FileViewType.Icons;
			ItemSize = new Size(180d, 240d);
			break;
		case ViewSortGroup.MediumIcons:  // 中图标
			FileViewType = FileViewType.Icons;
			ItemSize = new Size(120d, 170d);
			break;
		case ViewSortGroup.SmallIcons:  // 小图标
			FileViewType = FileViewType.Icons;
			ItemSize = new Size(80d, 130d);
			break;
		case ViewSortGroup.List:  // 列表，size.Width为0代表横向填充
			FileViewType = FileViewType.List;
			ItemSize = new Size(260d, 30d);
			break;
		case ViewSortGroup.Details:  // 详细信息
			FileViewType = FileViewType.Details;
			ItemSize = new Size(double.NaN, 30d);
			break;
		case ViewSortGroup.Tiles:  // 平铺
			FileViewType = FileViewType.Tiles;
			ItemSize = new Size(280d, 70d);
			break;
		case ViewSortGroup.Content:  // 内容
			FileViewType = FileViewType.Content;
			ItemSize = new Size(double.NaN, 70d);
			break;

		case ViewSortGroup.SortByName:
			SortBy = DetailListType.Name;
			break;
		case ViewSortGroup.SortByDateModified:
			SortBy = DetailListType.DateModified;
			break;
		case ViewSortGroup.SortByType:
			SortBy = DetailListType.Type;
			break;
		case ViewSortGroup.SortByFileSize:
			SortBy = DetailListType.FileSize;
			break;
		case ViewSortGroup.SortByDateCreated:
			SortBy = DetailListType.DateCreated;
			break;

		case ViewSortGroup.Ascending:
			IsAscending = true;
			break;
		case ViewSortGroup.Descending:
			IsAscending = false;
			break;

		case ViewSortGroup.GroupByNone:
			GroupBy = null;
			break;
		case ViewSortGroup.GroupByName:
			GroupBy = DetailListType.Name;
			break;
		case ViewSortGroup.GroupByDateModified:
			GroupBy = DetailListType.DateModified;
			break;
		case ViewSortGroup.GroupByType:
			GroupBy = DetailListType.Type;
			break;
		case ViewSortGroup.GroupByFileSize:
			GroupBy = DetailListType.FileSize;
			break;
		}

		// v1.2.12：切换视图前先提交进行中的内联编辑——视图重建会替换条目的可视化树，
		// 编辑框（及其焦点）随之销毁，先提交保证改名不丢失
		if (renamingItem != null) {
			CommitRename(renamingItem);
		}

		// v1.4.7（F-015）：CommitChange 异常隔离（原实现经 async void OnSwitchView 逃逸 → 进程终止；
		// 与 LoadDirectoryAsync finally 里的同名调用保持同款隔离）。仅记日志，后续保存/缩略图流程继续
		try {
			FileView.CommitChange();
		} catch (Exception ex) {
			App.Log("[View] CommitChange 失败: " + ex);
		}
		await SaveViewToDbAsync(null);

		var useLargeIcon = FileViewType is FileViewType.Icons or FileViewType.Tiles or FileViewType.Content;
		if (PathType == PathType.LocalFolder && useLargeIcon != loadDetailsOptions.UseLargeIcon) {
			loadDetailsOptions.UseLargeIcon = useLargeIcon;
			await LoadThumbnailsAsync();
		}
	}

	/// <summary>
	/// Ctrl+滚轮缩放（v1.2.0）：在图标类视图间按档位缩放，对应 TODO
	/// "图标太小时需要调整显示模式"。
	///
	/// 缩放链条（由大到小）：超大图标 → 大图标 → 中图标 → 小图标 → 列表；
	/// 缩到最小时自动切换为列表模式，从列表放大则回到小图标。
	/// 参照 Windows 资源管理器的 Ctrl+滚轮行为；档位尺寸与 <see cref="SwitchViewType"/> 一致。
	/// 仅当当前视图为图标类（Icons/List）时响应；其余视图（平铺/详情/内容）返回 false 不处理。
	/// </summary>
	/// <param name="zoomIn">true=放大（滚轮上滚），false=缩小</param>
	/// <returns>是否处理了本次缩放（false 时事件交回默认处理）</returns>
	public bool ZoomView(bool zoomIn) {
		// 档位表（尺寸必须与 SwitchViewType 保持同步）
		// v1.4.7（PF-039）：档位表提为静态只读字段（原每次 Ctrl+滚轮都 new 一个 5 元组数组）
		var levels = ZoomLevels;
		if (FileViewType is not (FileViewType.Icons or FileViewType.List)) {
			return false;  // 非图标类视图不参与缩放
		}
		// 定位当前档位：列表直接匹配；图标按 ItemWidth 取最近档（容忍用户手动微调过的尺寸）
		var current = -1;
		if (FileViewType == FileViewType.List) {
			current = levels.Length - 1;
		} else {
			var width = FileView.ItemWidth;
			var best = double.MaxValue;
			for (var i = 0; i < levels.Length; i++) {
				if (levels[i].Type != FileViewType.Icons) {
					continue;
				}
				var d = Math.Abs(levels[i].Width - width);
				if (d < best) {
					best = d;
					current = i;
				}
			}
		}
		if (current < 0) {
			return false;
		}
		var next = Math.Clamp(current + (zoomIn ? -1 : 1), 0, levels.Length - 1);
		if (next == current) {
			return true;  // 已到边界：吞掉事件（避免触发列表滚动）
		}
		var target = levels[next];
		// v1.2.1：节流——快速连续滚动时合并中间档位，只执行最后一次切换。
		// 每次 SwitchViewType 含视图重建（CommitChange）、数据库保存与缩略图重载，
		// 不节流时快速滚动会叠加多次（卡顿、闪烁、重复的 DB 写入）
		var now = Environment.TickCount64;
		if (now - lastZoomSwitchTicks < ZoomThrottleMs) {
			pendingZoomTarget = target.Group;
			EnsureZoomThrottleTimer();
			return true;
		}
		lastZoomSwitchTicks = now;
		App.Log("[Zoom] Ctrl+滚轮: " + FileViewType + " → " + target.Group);
		// 复用既有视图切换管线（含数据库保存与缩略图重载）；与菜单切换一样不等待
		_ = SwitchViewType(target.Group);
		return true;
	}

	/// <summary>v1.4.7（PF-039）：Ctrl+滚轮缩放档位表（静态只读；尺寸必须与 <see cref="SwitchViewType"/> 保持同步）</summary>
	private static readonly (ViewSortGroup Group, FileViewType Type, double Width, double Height)[] ZoomLevels = {
		(ViewSortGroup.GiantIcons, FileViewType.Icons, 260d, 320d),
		(ViewSortGroup.LargeIcons, FileViewType.Icons, 180d, 240d),
		(ViewSortGroup.MediumIcons, FileViewType.Icons, 120d, 170d),
		(ViewSortGroup.SmallIcons, FileViewType.Icons, 80d, 130d),
		(ViewSortGroup.List, FileViewType.List, 260d, 30d),
	};

	/// <summary>缩放节流窗口（毫秒）：窗口内的连续档位变更合并为最后一次（v1.2.1）</summary>
	private const int ZoomThrottleMs = 200;

	private long lastZoomSwitchTicks;
	private ViewSortGroup? pendingZoomTarget;
	private DispatcherTimer? zoomThrottleTimer;

	/// <summary>
	/// 确保缩放节流定时器在运行（v1.2.1）：窗口结束后执行待处理的最后一次档位切换。
	/// 定时器仅在"有被合并的切换"时存在，触发后自清理
	/// </summary>
	private void EnsureZoomThrottleTimer() {
		if (zoomThrottleTimer != null) {
			return;  // 已在计时：pendingZoomTarget 会被覆盖为最新档位
		}
		zoomThrottleTimer = new DispatcherTimer(DispatcherPriority.Background) {
			Interval = TimeSpan.FromMilliseconds(ZoomThrottleMs)
		};
		zoomThrottleTimer.Tick += (_, _) => {
			zoomThrottleTimer?.Stop();
			zoomThrottleTimer = null;
			if (pendingZoomTarget is not { } pending) {
				return;
			}
			pendingZoomTarget = null;
			lastZoomSwitchTicks = Environment.TickCount64;
			App.Log("[Zoom] 节流合并后执行: → " + pending);
			_ = SwitchViewType(pending);
		};
		zoomThrottleTimer.Start();
	}

	/// <summary>
	/// 切换视图模式后可能需要重新加载缩略图
	/// </summary>
	/// <returns></returns>
	private Task LoadThumbnailsAsync() {
		// 旧 cts 必须 Cancel + Dispose：只 Cancel 会产生"已取消但仍存活"的 CTS 对象，
		// 每次切换视图都留一个（其内部的取消回调注册表不会被释放）
		var previous = switchIconCts;
		var cts = switchIconCts = new CancellationTokenSource();
		var token = cts.Token;
		previous?.Cancel();
		// 可安全 Dispose：下面的任务持有的是 token 值，不再访问 cts 本身
		previous?.Dispose();
		// v1.4.7（PF-011）：只刷新"图标已实际加载"的项——未加载项（icon==null）在滚动进入视口时
		// 会按新的 UseLargeIcon 懒加载（本就正确），无需预取；且只重载图标（RefreshIconOnly）不重读文件属性：
		// 原实现把全部 FileItem 逐个 Refresh()（含从未渲染过的项 → 全表属性磁盘 IO + 缩略图提取，1000 张图 ≥1–5s）
		var list = Items.Where(static item => item is FileItem { IsIconLoaded: true }).Cast<FileItem>().ToList();
		return Task.Run(() => {
			foreach (var item in list) {
				if (token.IsCancellationRequested) {
					return;  // 已切换到新视图：停止旧任务，避免无谓开销
				}
				item.RefreshIconOnly();  // 仅重载图标；内部已隔离异常（文件可能已被删除）
			}
		}, token);
	}

	/// <summary>
	/// 存储到数据库
	/// </summary>
	/// <param name="fileView">为null表示新建，不为null就是修改，要确保是从Db里拿到的对象否则修改没有效果</param>
	/// <returns></returns>
	private Task SaveViewToDbAsync(FileView? fileView) {
		var fullPath = FullPath;
		// v1.4.7（PF-044）：快照提取为 CaptureFileViewSnapshot（与 OnApplyViewToAllFolders 共用）——
		// 必须在 UI 线程取值：DetailLists 惰性解码的缓存字段不是线程安全的，
		// 且这些属性只是普通字段读取，取值后就不再触碰视图对象
		var snapshot = CaptureFileViewSnapshot(fullPath);
		// SQLite 的查询与写入都是同步阻塞 IO：整段放到线程池，避免切换视图/排序时把 UI 线程卡住
		return Task.Run(() => {
			// v1.2.9：写库异常兜底（B4B-14）——Upsert/SaveAsync 抛 SqliteException（busy 30s 超时、
			// 磁盘错误）会沿 await 链冒泡到 async void 的 OnSwitchView（Ctrl+滚轮/菜单切换视图）→
			// DispatcherUnhandledException（Handled=false）终止进程。文件夹视图状态属非关键数据：
			// 失败记日志即可，不改变正常路径语义（成功路径返回值与调用方行为均不变）
			try {
				var dbCtx = DbMain.FileViewDbContext;
				if (fileView == null) {
					// v1.4.7（PF-014 / PF-017）：原实现先 FirstOrDefault 读旧行再逐字段覆盖——旧行没有任何字段
					// 被保留使用（白读 1 次连接 + 1 条 SQL + 1 个对象）。Add/Update 同为 INSERT OR REPLACE（Upsert），
					// 直接构造完整 FileView 写入即可（字段集合与被覆盖后的旧行完全一致）
					dbCtx.Update(snapshot);
				} else {
					Debug.Assert(fileView.FullPath == fullPath);
					fileView.SortBy = snapshot.SortBy;
					fileView.PathType = snapshot.PathType;
					fileView.IsAscending = snapshot.IsAscending;
					fileView.GroupBy = snapshot.GroupBy;
					fileView.FileViewType = snapshot.FileViewType;
					fileView.ItemSize = snapshot.ItemSize;
					fileView.DetailLists = snapshot.DetailLists;
					dbCtx.Update(fileView);
				}
				return dbCtx.SaveAsync();
			} catch (Exception e) {
				App.Log("[Database] 保存文件夹视图状态失败: " + fullPath + " | " + e.Message);
				return Task.CompletedTask;
			}
		});
	}

	/// <summary>
	/// v1.4.7（PF-044）：在 UI 线程快照当前视图设置并构造 FileView
	/// （SaveViewToDbAsync 与 OnApplyViewToAllFolders 共用；DetailLists 惰性解码缓存非线程安全，须在 UI 线程取值）。
	/// </summary>
	private FileView CaptureFileViewSnapshot(string fullPath) {
		return new FileView {
			FullPath = fullPath,
			PathType = PathType,
			SortBy = SortBy,
			IsAscending = IsAscending,
			GroupBy = GroupBy,
			FileViewType = FileViewType,
			ItemSize = ItemSize,
			DetailLists = DetailLists
		};
	}

	/// <summary>
	/// 「应用到所有文件夹」（v1.2.20 C4，方案 A）：
	/// 把当前文件夹的视图设置写为"全局默认"记录，并清除所有文件夹的独立记录——
	/// 之后所有文件夹（含从未访问过的）都从全局默认继承；在某文件夹再改视图即重新生成本目录记录。
	/// </summary>
	private async void OnApplyViewToAllFolders() {
		try {
			// 快照当前设置（v1.4.7 PF-044：与 SaveViewToDbAsync 共用 CaptureFileViewSnapshot——
			// DetailLists 惰性解码缓存非线程安全，须在 UI 线程取快照）
			var snapshot = CaptureFileViewSnapshot(FileView.GlobalDefaultPath);
			// SQLite 为同步阻塞 IO：整体放线程池
			await Task.Run(() => {
				var dbCtx = DbMain.FileViewDbContext;
				dbCtx.Add(snapshot);
				dbCtx.RemoveAllExcept(FileView.GlobalDefaultPath);
				return dbCtx.SaveAsync();
			});
			App.Log("[View] 已应用到所有文件夹（视图=" + snapshot.FileViewType + " 排序=" + snapshot.SortBy + " " + (snapshot.IsAscending ? "升序" : "降序") + "）");

			// v1.2.22（L2）：立即刷新其他已打开目录，使"统一视图"当场生效。
			// 原行为：全局默认只写库，其他已打开标签需"下次导航"才套用新设置 ——
			// 用户点了"应用到所有文件夹"却看到其他标签毫无变化，感知为"点了没反应"（功能逻辑排斥）。
			// 跳过来源标签（它自身即目标视图，无需刷新）。
			App.RefreshOpenFoldersExcept(this);
		} catch (Exception e) {
			// 视图状态属非关键数据：失败记日志即可（与 SaveViewToDbAsync 的兜底约定一致）
			App.Log("[View] 应用到所有文件夹失败: " + e.Message);
		}
	}

	private void OnClipboardChanged() {
		CanPaste = DataObjectContent.Clipboard.Type != DataObjectType.Unknown;
	}

	/// <summary>
	/// 导航历史最大条数，防止长会话导航时 historyEntries 无限增长（大对象常驻内存）
	/// </summary>
	private const int MaxHistoryCount = 100;

	private void AddHistory() {
		// v0.2：删除历史展示列表后，historyEntries 是导航历史的唯一结构：
		// 游标 nextHistoryIndex ∈ [0, historyEntries.Count]，historyCount 记录有效历史数。
		Debug.Assert(historyEntries.Count >= nextHistoryIndex);
		if (historyEntries.Count == nextHistoryIndex) {
			if (nextHistoryIndex > 0 && historyEntries[nextHistoryIndex - 1].FullPath == FullPath) {
				// 相同就不记录（与上一条比较用快照路径，不读历史对象）
				return;
			}
			historyEntries.Add((FullPath, Folder.DisplayText));  // v1.2.9（搁置项 1）：导航/提示用路径快照
			if (historyEntries.Count > MaxHistoryCount) {
				historyEntries.RemoveAt(0);  // 移除最旧历史，索引整体前移
				nextHistoryIndex--;
			}
		} else {
			historyEntries[nextHistoryIndex] = (FullPath, Folder.DisplayText);
			for (var i = historyEntries.Count - 1; i > nextHistoryIndex; i--) {
				historyEntries.RemoveAt(i);
			}
		}
		nextHistoryIndex++;
		historyCount = nextHistoryIndex;
	}

	/// <summary>
	/// 刷新当前目录。
	/// 会从文件监视线程（线程池）调用，而 <see cref="LoadDirectoryAsync"/> 内部会执行
	/// WPF 对象操作（FileView.CommitChange 触发视图重建、绑定更新等），
	/// 必须在 UI 线程执行，否则抛跨线程异常导致进程崩溃。
	/// </summary>
	public void Refresh() {
		// 路径快照在"发起时"取得（B1-25）：watcher 风暴后的回调经 BeginInvoke 排队，
		// 排队期间用户可能已切换目录——过期回调若仍按当前路径重载，会把刚离开的目录
		// 又全量加载一遍（列表闪回旧内容）。执行时快照不一致则跳过；
		// 新目录有自己的加载与刷新链路，不会因此漏刷新
		var path = FullPath;
		RunOnUiThread(() => {
			if (!string.Equals(FullPath, path, StringComparison.OrdinalIgnoreCase)) {
				return;
			}
			// v1.2.22（审计发现）：刷新前先提交进行中的内联编辑。
			// 列表重建会替换条目的可视化树、销毁编辑框（与 OnSwitchView 同一根因），
			// 原实现只有 OnSwitchView 提交编辑，而 Refresh 的触发路径已显著增多
			//（设置变更刷新 L1 / watcher / 手动刷新）——正在重命名时任一触发都会静默丢失改名
			if (renamingItem != null) {
				CommitRename(renamingItem);
			}
			_ = LoadDirectoryAsync(path, false);
		});
	}

	/// <summary>
	/// 确保在 UI 线程执行（已在 UI 线程则直接执行）
	/// </summary>
	private void RunOnUiThread(Action action) {
		if (isDisposed) {
			return;
		}
		if (dispatcher.CheckAccess()) {
			action();
		} else {
			dispatcher.BeginInvoke(() => {
				if (!isDisposed) {
					action();
				}
			});
		}
	}

	/// <summary>
	/// 取消取消令牌源并隔离"已处置"竞态（B1-02）：Dispose 路径与导航路径并发时，
	/// Cancel 可能落在已被 Dispose 的实例上（CancellationTokenSource.Cancel 对已处置
	/// 实例抛 ObjectDisposedException）。语义上此时取消目的已达成，忽略即可。
	/// 对已取消实例再次 Cancel 是安全的（幂等），调用方无需去重
	/// </summary>
	private static void TryCancelCts(CancellationTokenSource source) {
		try {
			source.Cancel();
		} catch (ObjectDisposedException) {
			// 实例已被并发处置：取消语义已由处置方保证，忽略
		}
	}

	/// <summary>
	/// 加载一个文件夹路径，不会产生任何异常
	/// </summary>
	/// <param name="path">如果为null或者WhiteSpace，就加载“此电脑”</param>
	/// <param name="recordHistory">是否记录历史，返回、前进就为false</param>
	/// <param name="selectedPath">如果是返回，那就把这个设为返回前选中的那一项</param>
	/// <returns></returns>
	public async Task<bool> LoadDirectoryAsync(string? path, bool recordHistory = true, string? selectedPath = null) {
		if (isDisposed) {
			return false;  // 已释放（标签已关闭）：不再加载，避免访问已释放的 cts/dispatcher
		}
		watcher.Enabled = false;
		// v1.3.2（P1-5 修复）：每次加载递增代次，供延迟回调校验
		var myLoadGeneration = ++loadGeneration;
		IsLoading = true;
		switchIconCts?.Cancel();
		SelectedItems.Clear();
		// 取消仍可能在途的上一轮加载（B1-02）：经 TryCancelCts 隔离"已处置"竞态——
		// 与 Dispose 的 cts 处置并发时，Cancel 可能落在已处置实例上
		// （ObjectDisposedException），此时取消目的已由处置方保证，忽略即可
		TryCancelCts(cts);

		// v1.3.2（P1-3 修复）：切目录前必须先结束进行中的内联编辑 ——
		// 否则 (a) 用户在编辑框里输入的名字静默丢失；(b) renamingItem 指向即将被清空的旧条目
		// （悬挂引用），该标签之后按 F2 会命中一个不在列表里的对象，表现为"F2 永久失效"。
		// 与"切换视图前提交"（SwitchViewType 内同样的处理）保持一致。
		if (renamingItem != null) {
			CommitRename(renamingItem);
		}

		// v1.3.2（P1-1 修复）：**先清空列表，再**释放旧目录 ——
		// zip 目录的条目（ZipItem 等）持有归档流；若先 Dispose 归档，这些条目仍留在 Items 里，
		// 在新目录枚举完成前（LoadDirectoryCoreAsync 内部才清空）用户双击它们 →
		// ZipArchive 已释放 → ObjectDisposedException → 从 async void 双击处理器逃逸 → 进程终止。
		Items.Clear();
		ItemIndexClear();
		if (Folder is IDisposable disposable) {
			disposable.Dispose();
		}

		try {
			return await LoadDirectoryCoreAsync(path, recordHistory, selectedPath, myLoadGeneration);
		} finally {
			// 统一收尾：中途取消/失败提前 return（原实现在这些路径上跳过了收尾）也必须刷新文件夹相关 UI，
			// 否则后退/前进后 CanGoBack/CanGoForward 与按钮提示文字停留在旧值。
			// CommitChange 会重建视图模板、UpdateFolderUI 会更新按钮状态，都必须在 UI 线程执行——
			// 本方法的所有调用点都在 UI 线程（命令、双击、Refresh 经 RunOnUiThread、选择切换）
			// B3 诊断：这两步在 UI 线程上执行，若耗时（>150ms）记日志（排查首屏加载尾段卡顿）
			var sw1 = Stopwatch.GetTimestamp();
			// v1.3.0（P0 修复）：finally 内的异常会**顶替返回值**外抛 —— 本方法的调用方包含
			// async void 事件处理器（双击目录），异常会一路逃到 DispatcherUnhandledException
			// （App 设 Handled=false）→ 进程终止。收尾步骤必须彼此隔离：任一失败不得影响其它步骤
			// 与调用方（CommitChange 会重建视图模板，项目历史上出现过"NaN DesiredSize → 进程终止"）。
			try {
				UpdateFolderUI();
			} catch (Exception ex) {
				App.Log("[LoadTail] UpdateFolderUI 失败: " + ex);
			}
			var sw2 = Stopwatch.GetTimestamp();
			try {
				FileView.CommitChange();
			} catch (Exception ex) {
				App.Log("[LoadTail] CommitChange 失败: " + ex);
			}
			var sw3 = Stopwatch.GetTimestamp();
			var ms1 = (sw2 - sw1) * 1000.0 / Stopwatch.Frequency;
			var ms2 = (sw3 - sw2) * 1000.0 / Stopwatch.Frequency;
			if (ms1 + ms2 > 150) {
				App.Log("[LoadTail] 收尾段耗时: UpdateFolderUI=" + ms1.ToString("F0") + "ms CommitChange=" + ms2.ToString("F0") + "ms");
			}
		}
	}

	/// <summary>
	/// <see cref="LoadDirectoryAsync"/> 的实际加载逻辑。
	/// 拆出来是为了让"无论成功、取消还是失败都要执行的收尾"（UpdateFolderUI/CommitChange）只写一次：
	/// 本方法内部有多处提前 return，统一由外层 finally 兜底
	/// </summary>
	private async Task<bool> LoadDirectoryCoreAsync(string? path, bool recordHistory, string? selectedPath, int loadGen) {
		// v1.3.2（P1-5 修复）：本方法的结论只对"发起它的那一代"有效。
		// 快速切换目录时，旧一代的延迟回调会在新一代开始后才执行 —— 若不校验代次，
		// 会把旧目录的 GroupBy 套到新目录上，并抹掉新加载的加载态（用户看到"闪一下又不转了"）。
		void EndLoading() {
			if (loadGen == loadGeneration && !isDisposed) {
				IsLoading = false;
			}
		}
		path = path?.Trim();
		if (string.IsNullOrEmpty(path)) {
			Folder = HomeFolderItem.Singleton;
			PathType = PathType.Home;
		} else {
			FolderItem? folder;
			try {
				(folder, PathType) = FolderItem.ParsePath(path);
			} catch (Exception e) {
				ContentDialog.Error(e.Message, "CannotOpenPath".L(), OwnerWindow);
				await ErrorGoBack();
				return false;
			}

			if (folder == null) {
				string? location;
				try {
					location = PathType == PathType.LocalFile ? path
						: await Task.Run(() => FileUtils.FindFileLocation(path));
				} catch (Exception ex) {
					logger.Exception(ex);
					ContentDialog.Error(ex.Message, "CannotOpenPath".L(), OwnerWindow);
					if (loadGen == loadGeneration && !isDisposed) {
						await ErrorGoBack();
					}
					return false;
				}
				if (loadGen != loadGeneration || isDisposed) {
					return false;
				}
				if (location != null) {
					try {
						Process.Start(new ProcessStartInfo(location) {
							UseShellExecute = true
						});
					} catch (Exception ex) {
						logger.Exception(ex);
					}
				} else {
					ContentDialog.Error("#InvalidPath".L(), "CannotOpenPath".L(), OwnerWindow);
				}

				await ErrorGoBack();
				return false;
			}
			Folder = folder;
		}

		FileItemCommand.Folder = Folder;

		if (PathType == PathType.LocalFolder) {
			try {
				watcher.Path = Folder.FullPath;
				watcher.Enabled = true;
			} catch (Exception ex) {
				// v1.3.5（P2 修复）：原实现只弹一句硬编码英文 "Error watcher"，无异常详情、无日志。
				// 目录监视器附加失败（路径过长/无权限/网络盘断开）后该标签页**此后不会自动刷新**
				// （复制进来的文件不出现），用户在日志里也查不到原因。
				App.Log("[Watcher] 目录监视器附加失败（该目录需手动刷新）: " + Folder.FullPath + " | " + ex);
				Hc.MessageBox.Error("Error".L() + ": " + ex.Message);
			}
		}

		// B3 性能基线：原为 #if DEBUG 的 Trace 打点（Release 下丢失），
		// 改为总是记录并汇总到 app.log 一行——量化大目录加载的各阶段成本分布。
		// 打点本身开销极小（Stopwatch 读计数 + StringBuilder 追加），不影响性能结论
		var sw = Stopwatch.StartNew();
		var loadMarks = new System.Text.StringBuilder(64);

		try {
			OnPropertyChanged(nameof(Folder));
			OnPropertyChanged(nameof(FullPath));
			OnPropertyChanged(nameof(TabToolTip));  // v1.2.0：标签 ToolTip 随路径更新
		} catch (Exception e) {
			logger.Exception(e, false);
			ContentDialog.Error(string.Format("#ExplorerXCannotFind...".L(), path), "Error".L(), OwnerWindow);
			await ErrorGoBack();
			return false;
		}

		if (recordHistory) {
			AddHistory();
		}

		// 交换到全新实例并处置旧实例（B1-02）：
		// ① 旧实现每次导航只替换字段、从不 Dispose 旧实例——快速连续导航会累积常驻的
		//    CTS（取消回调注册表不释放）；这里交换后补上 Dispose，与 LoadThumbnailsAsync
		//    的 switchIconCts 保持同款模式；
		// ② token 从局部变量取得（而非交换后的字段）：在途任务都持 token 值，
		//    源被处置后 token.IsCancellationRequested 仍可安全读取，不受后续处置影响
		var newCts = new CancellationTokenSource();
		var token = newCts.Token;
		var previousCts = cts;
		cts = newCts;
		TryCancelCts(previousCts);
		previousCts.Dispose();
		if (token.IsCancellationRequested) {
			EndLoading();
			return false;
		}

		loadMarks.Append("属性=").Append(sw.ElapsedMilliseconds).Append("ms ");
		sw.Restart();

		// 查找数据库看有没有存储当前目录
		FileView? savedView;
		try {
			var fullPath = FullPath;
			// SQLite 查询是同步阻塞 IO：放到线程池执行，避免每次导航都在 UI 线程上等磁盘。
			// 查询结果在 await 之后应用——调用点都在 UI 线程，await 会回到 UI 线程，属性通知与绑定更新仍在线程内完成
			// v1.4.7（PF-014）：一次 Task.Run + 一次 SQL 往返取"本目录记录，否则回退全局默认记录"——
			// 原实现两次串行 await Task.Run：两次线程池跳转 + 两次连接/查询 + 两次 UI 线程续体排队
			savedView = await Task.Run(() => DbMain.FileViewDbContext.FirstOrDefaultOrGlobal(fullPath));
			if (savedView != null) { // 如果存储了（本目录独立记录或全局默认），那就获取用户定义的视图模式
				SortBy = savedView.SortBy;
				IsAscending = savedView.IsAscending;
				FileViewType = savedView.FileViewType;
				if (FileViewType == FileViewType.Details) {
					// v1.2.20（C4）：全局默认记录的 PathType 可能与当前不符（如在普通文件夹里设置的全局默认
					// 被应用到"此电脑"本机视图）——此时忽略其列定义，交回按当前 PathType 取默认列，
					// 避免把普通文件夹的列（名称/日期/类型/大小）错用到本机视图（本机视图列含可用空间/文件系统等）
					DetailLists = savedView.PathType == PathType
						|| string.Equals(savedView.FullPath, FullPath, StringComparison.OrdinalIgnoreCase)
						? savedView.DetailLists : null;
					ItemSize = new Size(0d, 30d);
				} else {
					// v1.2.20（C4 顺带加固，实测发现）：防御 DB 异常 ItemSize（0/负值）。
					// 图标类视图的 ItemSize 直接驱动 VirtualizingWrapPanel 布局：实测宽度为 0 时
					// 面板返回 NaN DesiredSize → Dispatcher 未处理异常 → 进程终止（本次验证复现）。
					// NaN 是合法值（表示"用容器宽度"），仅拦截非正数并回退到安全尺寸
					var savedSize = savedView.ItemSize;
					var sizeInvalid = (!double.IsNaN(savedSize.Width) && savedSize.Width <= 0)
						|| (!double.IsNaN(savedSize.Height) && savedSize.Height <= 0);
					ItemSize = sizeInvalid ? new Size(0d, 30d) : savedSize;
				}
			}
		} catch (Exception ex) {
			// v1.3.5（P2 修复）：原先静默吞掉 —— 异常后走"无记录"分支，用户的排序方式/视图模式
			// 被**静默重置为默认**（详细信息 + 按名称升序），日志里毫无线索
			App.Log("[Database] 读取视图状态失败（回退默认视图）: " + ex.Message);
			savedView = null;
		}

		if (token.IsCancellationRequested) {
			EndLoading();
			return false;
		}

		if (savedView == null) {
			SortBy = DetailListType.Name;
			IsAscending = true;
			FileViewType = FileViewType.Details;  // 没有保存，默认使用详细信息
			DetailLists = null;
			ItemSize = new Size(0d, 30d);
		}
		GroupBy = null;

		loadMarks.Append("数据库=").Append(sw.ElapsedMilliseconds).Append("ms ");
		sw.Restart();

		if (token.IsCancellationRequested) {
			EndLoading();
			return false;
		}

		List<FileListViewItem> fileListViewItems;
		FileListViewItem? scrollIntoItem;

		try {
			(fileListViewItems, scrollIntoItem) = await Task.Run(() => {
				var items = Folder.EnumerateItems(selectedPath, loadDetailsOptions, out var selectedItem, token);
				return (items, selectedItem);
			}, token);
		} catch (Exception e) {
			if (e is TaskCanceledException) {
				return false;
			}
			logger.Exception(e);
			await ErrorGoBack();
			return false;
		}

		if (token.IsCancellationRequested) {
			EndLoading();
			return false;
		}

		if (scrollIntoItem != null) {
			SelectedItems.Add(scrollIntoItem);
		}

		loadMarks.Append("枚举=").Append(sw.ElapsedMilliseconds).Append("ms ");
		sw.Restart();
		Items.Clear();
		ItemIndexClear();         // v1.2.9（搁置项 2）：新目录加载前清空索引与节流表（与 Clear 成对）
		// v1.4.7（F-015）：CommitChange（视图重建）异常隔离——原实现异常从本方法逃逸（调用点多为 async void
		// → 进程终止），且 IsLoading 永久停在 true。记日志 + 结束加载态 + 放弃本代加载
		try {
			FileView.CommitChange();  // 一旦调用这个，模板就会改变，所以要在清空之后，不然会导致排版混乱和绑定失败
		} catch (Exception ex) {
			App.Log("[Load] CommitChange 失败: " + ex);
			EndLoading();
			return false;
		}
		loadDetailsOptions.UseLargeIcon = FileViewType is FileViewType.Icons or FileViewType.Tiles or FileViewType.Content;

		if (fileListViewItems.Count > 0) {
			Items.AddRange(fileListViewItems);
			ItemIndexAddRange(fileListViewItems);  // v1.2.9（搁置项 2）：索引同步（批量装载）
			_ = dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => {
				// v1.4.7（F-014）：延迟回调必须校验代次——快速导航后旧一代的回调会晚于新加载执行，
				// 不能把旧目录的 GroupBy 套到新目录、或对新目录 ScrollIntoView
				if (loadGen != loadGeneration || isDisposed) {
					return;
				}
				GroupBy = savedView?.GroupBy;  // Loaded之后再执行，不然会非常卡QAQ
				FileListView?.ScrollIntoView(scrollIntoItem);
				EndLoading();
			});
		} else {
			EndLoading();
		}

		loadMarks.Append("列表=").Append(sw.ElapsedMilliseconds).Append("ms ");
		sw.Restart();

		// UpdateFolderUI 已由 LoadDirectoryAsync 的 finally 统一调用（提前返回的路径同样会执行）
		UpdateFileUI();
		if (token.IsCancellationRequested) {
			return false;
		}
		loadMarks.Append("UI=").Append(sw.ElapsedMilliseconds).Append("ms ");

		// B3 性能基线：一行汇总（含项数、阶段耗时、内存），便于对比不同目录规模的成本
		var usedMb = 0L;
		try {
			usedMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
		} catch {
			// 内存读取失败不影响日志
		}
		App.Log("[Load] " + Folder.Name + " 项数=" + fileListViewItems.Count + " " + loadMarks
			+ "内存=" + usedMb + "MB " + Shell32Interop.IconStatsSnapshot()
			+ " | " + IconHelper.IconLoadStatsSnapshot());
		return !token.IsCancellationRequested;
	}

	/// <summary>
	/// 遇到错误需要返回
	/// </summary>
	/// <returns></returns>
	private Task ErrorGoBack() {
		if (CanGoBack) {
			// v1.2.9（搁置项 1）：读路径快照而非历史对象（历史对象可能已被释放，见 historyEntries 注释）
			var originalPath = historyEntries[--nextHistoryIndex].FullPath;
			while (nextHistoryIndex > 1) {
				var currentPath = historyEntries[nextHistoryIndex - 1].FullPath;
				var prevPath = historyEntries[nextHistoryIndex].FullPath;
				if (currentPath.Length > prevPath.Length && currentPath.StartsWith(prevPath)) {  // 如果这个路径包含了之前的路径，那还是不行，继续回退
					nextHistoryIndex--;
				} else if (currentPath == originalPath) {  // 如果相等，还是不得行
					nextHistoryIndex--;
				} else {
					break;
				}
			}
			return LoadDirectoryAsync(historyEntries[nextHistoryIndex - 1].FullPath, false, FullPath);
		}
		return LoadDirectoryAsync(null, false, FullPath);
	}

	/// <summary>
	/// 回到上一页
	/// </summary>
	public Task GoBackAsync() {
		if (CanGoBack) {
			// v1.2.9（搁置项 1）：历史只存路径快照——LoadDirectoryAsync 内部重新 ParsePath 创建
			// 全新的 Folder（zip 场景会重新打开压缩包流），不复用历史中可能已释放的对象
			nextHistoryIndex--;
			return LoadDirectoryAsync(historyEntries[nextHistoryIndex - 1].FullPath, false, historyEntries[nextHistoryIndex].FullPath);
		}
		return Task.FromResult(false);
	}

	/// <summary>
	/// 前进一页
	/// </summary>
	public Task GoForwardAsync() {
		if (CanGoForward) {
			nextHistoryIndex++;
			return LoadDirectoryAsync(historyEntries[nextHistoryIndex - 1].FullPath, false, nextHistoryIndex >= historyEntries.Count ? null : historyEntries[nextHistoryIndex].FullPath);
		}
		return Task.FromResult(false);
	}

	/// <summary>
	/// 向上一级
	/// </summary>
	/// <returns></returns>
	public Task GoToUpperLevelAsync() {
		if (CanGoToUpperLevel) {
			if (FullPath.Length == 3) {
				return LoadDirectoryAsync(null);
			}
			var lastIndexOfSlash = FullPath.LastIndexOf('\\');
			return lastIndexOfSlash switch {
				-1 => LoadDirectoryAsync(null, true, FullPath),
				2 => LoadDirectoryAsync(FullPath[..3], true, FullPath),  // 例如F:\，此时需要保留最后的\
				_ => LoadDirectoryAsync(FullPath[..lastIndexOfSlash], true, FullPath)
			};
		}
		return Task.FromResult(false);
	}

	/// <summary>
	/// 和文件夹相关的UI，和是否选中文件无关
	/// </summary>
	private void UpdateFolderUI() {
		OnPropertyChanged(nameof(CanPaste));
		OnPropertyChanged(nameof(CanGoBack));
		OnPropertyChanged(nameof(CanGoForward));
		OnPropertyChanged(nameof(GoBackButtonToolTip));
		OnPropertyChanged(nameof(GoForwardButtonToolTip));
		OnPropertyChanged(nameof(CanGoToUpperLevel));
		OnPropertyChanged(nameof(GoToUpperLevelButtonToolTip));
	}

	/// <summary>
	/// 和文件相关的UI，选择更改时更新
	/// </summary>
	private void UpdateFileUI() {
		if (PathType == PathType.Home) {
			// v1.2.19（G4）：本机视图选中单个驱动器 → 状态栏显示其"可用/总计"空间概览
			// （原先恒为 null，驱动器空间只能在主页磁贴查看）
			SelectedFileItemsSizeText = SelectedItems.Count == 1 && SelectedItems.FirstOrDefault() is DiskDriveItem drive
				? drive.SpaceOverviewString
				: null;
		} else {
			var size = SelectedFilesSize;
			SelectedFileItemsSizeText = size == -1 ? null : FileUtils.FormatByteSize(size);
		}
		OnPropertyChanged(nameof(IsItemSelected));
		OnPropertyChanged(nameof(CanDeleteOrCut));
		OnPropertyChanged(nameof(SelectedFileItemsCountVisibility));
		OnPropertyChanged(nameof(SelectedFileItemsCount));
		OnPropertyChanged(nameof(SelectedFileItemsSizeText));
	}

	/// <summary>
	/// 在独立的新窗口打开路径（双击盘符/文件夹时按住 Shift 触发）。
	/// 调用链位于 async void（FileListViewItem_OnDoubleClicked）中，构造/Show 抛出的
	/// 异常（U 盘/移动硬盘刚拔出、网络盘断开导致盘符解析失败等）若逃逸会直达
	/// DispatcherUnhandledException（App 设 Handled=false）→ 进程闪退，因此必须就地捕获。
	/// 提示风格与侧边栏打开文件失败（MainWindow.SideBarItem_OnClick）一致
	/// </summary>
	private void OpenInNewWindow(string path) {
		try {
			new MainWindow(path).Show();
		} catch (Exception e) {
			App.Log("[OpenInNewWindow] 独立窗口打开失败: " + path + " | " + e.Message);
			Hc.MessageBox.Error(e.Message, "FailedToOpenFile".L());
		}
	}

	public async void FileListViewItem_OnDoubleClicked(object? args) {
		// v1.3.0（P0 修复）：async void 无法把异常传回调用方 —— await 之后的任何异常都会直达
		// DispatcherUnhandledException（App.xaml.cs 设 Handled=false）→ 进程终止。
		// 全局核查确认：这是本类 19 处 async void 中唯一没有异常隔离的事件处理器。
		try {
			if (args is not ItemClickEventArgs e) {
				return;
			}
			var isCtrlPressed = Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl);
			var isShiftPressed = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
			var isAltPressed = Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt);
			switch (e.Item) {
			// 双击事件
			case DiskDriveItem ddi:
				if (isCtrlPressed) {
					await OwnerTabControl.OpenPathInNewTabAsync(ddi.Drive.Name);
				} else if (isShiftPressed) {
					OpenInNewWindow(ddi.Drive.Name);
				} else if (isAltPressed) {
					Shell32Interop.ShowProperties(ddi);
				} else {
					await LoadDirectoryAsync(ddi.Drive.Name);
				}
				break;
			case FileSystemItem fsi:
				if (isAltPressed) {
					Shell32Interop.ShowProperties(fsi);
				} else {
					if (fsi.IsFolder) {
						if (isCtrlPressed) {
							await OwnerTabControl.OpenPathInNewTabAsync(fsi.FullPath);
						} else if (isShiftPressed) {
							OpenInNewWindow(fsi.FullPath);
						} else {
							await LoadDirectoryAsync(fsi.FullPath);
						}
					} else {
						// v1.4.7（F-005）：传入"发起双击的窗格"（本标签所属 OwnerTabControl，PF-001 后随移动更新）
						FileItemCommand.OpenFile(fsi, isCtrlPressed || isShiftPressed, OwnerTabControl);
					}
				}
				break;
			}
		} catch (Exception ex) {
			App.Log("[DoubleClick] 打开项失败: " + ex);
			ContentDialog.Error(ex.Message);
		}
	}

	public void ChangeSelection(SelectionChangedEventArgs e) {
		foreach (FileListViewItem addedItem in e.AddedItems) {
			SelectedItems.Add(addedItem);
			addedItem.IsSelected = true;
		}
		foreach (FileListViewItem removedItem in e.RemovedItems) {
			SelectedItems.Remove(removedItem);
			removedItem.IsSelected = false;
		}
		// 选中集必须同步更新（上面的循环），但"刷新 UI"要合并：
		// 全选 / 反选 / Shift 连选是逐项改 IsSelected，会触发多次 SelectionChanged，
		// 每次都跑 UpdateFileUI（其中 SelectedFilesSize 会遍历整个选中集）——
		// 上万项时是 O(n²) 级开销，表现为批量选择后界面明显卡顿。
		// 合并到本轮消息处理末尾统一刷新一次即可（Background 优先级，用户无感）
		if (selectionUpdateScheduled || isDisposed) {
			return;
		}
		selectionUpdateScheduled = true;
		try {
			OwnerWindow.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => {
				selectionUpdateScheduled = false;
				if (!isDisposed) {
					UpdateFileUI();
				}
			});
		} catch (Exception ex) {
			// 调度失败（窗口已关闭/Dispatcher 已停止）：退回同步刷新，保证状态最终一致
			selectionUpdateScheduled = false;
			App.Log("[FileTabViewModel] 合并刷新选择状态失败，改为同步刷新: " + ex.Message);
			UpdateFileUI();
		}
	}

	/// <summary>
	/// 是否已排入一次选择状态刷新（合并多次 SelectionChanged）
	/// </summary>
	private bool selectionUpdateScheduled;

	/// <summary>
	/// v1.4.7（PF-002）：按数据对象的 IsSelected 标志重建 SelectedItems（Ctrl+I 反选后调用——
	/// 虚拟化下未生成容器的项不会触发 SelectionChanged，ChangeSelection 收不到它们）。
	/// 一次 O(N) 扫描 + 一次 UI 刷新，保证选中集与数据标志一致
	/// </summary>
	public void ResyncSelectedItemsFromFlags() {
		SelectedItems.Clear();
		foreach (var item in Items) {
			if (item.IsSelected) {
				SelectedItems.Add(item);
			}
		}
		UpdateFileUI();
	}

	private void Watcher_OnError(Exception e) {
		if (e is Win32Exception { NativeErrorCode: 5 }) {  // 当前目录不存在了，被删除
			// 向上逐级回溯到最近存在的父目录。
			// 原实现每轮都用 FullPath 取父路径（循环体不推进），父目录也不存在时
			// 会陷入死循环：单核 100% 占用、工作线程永久卡死、列表不再刷新。
			var probe = FullPath;
			string? parentPath = null;
			for (var depth = 0; depth < 64; depth++) {   // 限制回溯层数，防御异常路径
				var candidate = Path.GetDirectoryName(probe);
				if (string.IsNullOrEmpty(candidate)) {
					break;   // 已到根（如 C:\），无更上层
				}
				var di = new DirectoryInfo(candidate);
				di.Refresh();
				if (di.Exists) {
					parentPath = candidate;
					break;
				}
				probe = candidate;   // 关键：继续向上
			}
			if (parentPath != null) {
				// 经由 RunOnUiThread：本方法是监视线程回调，不能在非 UI 线程启动目录加载
				RunOnUiThread(() => _ = LoadDirectoryAsync(parentPath, false));
			}
		} else if (e is InternalBufferOverflowException) {
			// 文件系统事件缓冲区溢出：此期间的变化已丢失，必须全量重扫否则列表长期缺项
			logger.Warn("文件监视缓冲区溢出，执行全量刷新");
			Refresh();
		} else {
			logger.Error(e.Message);
		}
	}

	/// <summary>
	/// v1.4.7（PF-006）：watch 风暴判据——待分发队列积压超过该值即视为风暴（解压/复制大量文件），
	/// 丢弃积压的逐条事件并合并为一次全量刷新。
	/// 原实现用 isWatcherBusy/watcherDirty 判重入，但 ThreadedFileSystemWatcher 的分发线程是
	/// 同步内联调用 Watcher_OnChanged（同一线程顺序执行，不存在重入）→ 判据恒不成立（死代码），
	/// 风暴期间事件仍逐条增量处理 + changeQueue 无界积压。
	/// </summary>
	private const int WatcherStormQueueThreshold = 200;

	/// <summary>已排入一次风暴全量刷新（0/1）——同一风暴内的后续触发合并到这一次</summary>
	private int watcherStormRefreshPending;

	/// <summary>
	/// v1.4.7（PF-006）：风暴期间合并为一次全量刷新（同一时刻最多排入一次）。
	/// 与 <see cref="Refresh"/> 相同：路径快照在发起时取得，执行时路径已变（用户已导航）则跳过。
	/// </summary>
	private void RequestWatcherStormRefresh() {
		if (Interlocked.Exchange(ref watcherStormRefreshPending, 1) != 0) {
			return;
		}
		var path = FullPath;
		RunOnUiThread(() => {
			Interlocked.Exchange(ref watcherStormRefreshPending, 0);
			if (isDisposed || !string.Equals(FullPath, path, StringComparison.OrdinalIgnoreCase)) {
				return;
			}
			if (renamingItem != null) {
				CommitRename(renamingItem);
			}
			_ = LoadDirectoryAsync(path, false);
		});
	}

	private void Watcher_OnChanged(FileSystemChangeEvent e) {
		// v1.4.7（PF-006）：风暴判据改"待分发队列积压"（分发线程同步内联调用本方法，不存在重入）：
		// 积压超过阈值 → 清空积压 + 合并为一次全量刷新（重扫真实文件系统状态，最终一致）
		if (watcher.QueueLength > WatcherStormQueueThreshold) {
			watcher.ClearPendingEvents();
			RequestWatcherStormRefresh();
			return;
		}
		// 重命名事件的 e.FullPath 是**新**路径，旧条目要用 OldFullPath 才能找到；
		// 其余事件用 FullPath。路径比较必须忽略大小写（NTFS 不区分大小写）
		var lookupPath = e.ChangeType == WatcherChangeTypes.Renamed && e.OldFullPath != null
			? e.OldFullPath
			: e.FullPath;
		// 取消（导航/关闭）中的陈旧事件直接丢弃（原实现把该检查放在 O(N) 扫描循环内，
		// 现命中为 O(1) 无"扫描过程"，前移到入口保持同等意图）
		if (cts.IsCancellationRequested) {
			return;
		}
		// v1.2.9（搁置项 2）：改走 FullPath 索引字典 O(1) 命中——原实现每个事件对
		// Items.OfType<FileSystemItem>() 做一次 O(N) 线性扫描（万项目录 + 解压/复制风暴时
		// 每事件一次全表比较，CPU 占用可观）。字典由所有 Items 变更路径同步维护（ItemIndex* 助手），
		// 且 FileListViewItem.FullPath 不可变，不会出现"项在集合中但索引失配"
		var oldItem = ItemIndexLookup(lookupPath);
		switch (e.ChangeType) {
		case WatcherChangeTypes.Created: {
			if (oldItem == null) {
				FileSystemItem newItem;
				if (Directory.Exists(e.FullPath)) {
					newItem = new FolderItem(new DirectoryInfo(e.FullPath), loadDetailsOptions);
				} else if (File.Exists(e.FullPath)) {
					newItem = new FileItem(new FileInfo(e.FullPath), loadDetailsOptions);
				} else {
					return;
				}
				// 锁内原子"查重+添加"（B1-11）：与 AddSingleItem（UI 线程）并发添加
				// 同一文件时，仅靠上面的预扫描无法防住"查重通过 → 添加"之间的窗口，
				// 两个线程可能各自添加一份 → 源列表出现重复 FullPath 条目
				// v1.2.9（搁置项 2）：加入索引字典——返回的可能是新项或等价的已存在项
				// v1.4.7（PF-010）：按 FullPath 比较器 O(1) 原子命中（原为锁内 O(N) 谓词扫描）
				ItemIndexAdd(Items.AddIfNotExists(newItem));
			} else {
				// v1.2.9（B1-01）：原每事件 Task.Run(oldItem.Refresh)——复制大文件期间进度写入
				// 会产生大量重复事件 → 大量小任务；现按项节流（200ms 窗口内合并）。
				// TODO（沿旧注释）：需要一个专有线程去加载……
				RefreshItemThrottled(oldItem);
			}
			break;
		}
		case WatcherChangeTypes.Changed:
			if (oldItem != null) {
				RefreshItemThrottled(oldItem);  // v1.2.9（B1-01）：同上，按项节流替代每事件 Task.Run
			}
			break;
		case WatcherChangeTypes.Renamed: {
			FileSystemItem? newItem = null;
			if (Directory.Exists(e.FullPath)) {
				newItem = new FolderItem(new DirectoryInfo(e.FullPath), loadDetailsOptions);
			} else if (File.Exists(e.FullPath)) {
				newItem = new FileItem(new FileInfo(e.FullPath), loadDetailsOptions);
			}
			if (newItem == null) {
				if (oldItem != null) {
					Items.Remove(oldItem);
					ItemIndexRemove(oldItem);  // v1.2.9（搁置项 2）：索引同步
				}
				break;
			}
			// 必须在集合锁内完成"查找+替换"（原子）：
			// 本程序内改名（StartRename）在 File.Move 后会立即从 UI 线程 Items.Remove 旧条目，
			// 与 watcher 存在竞态——拿到 oldItem 后、替换前，UI 的 Remove 可能已把它移除，
			// 此时替换必须失败并降级为 Add（否则新条目既不替换也没添加 → 改名后的文件从列表消失）。
			// v1.4.7（PF-010）：oldItem 由 O(1) 索引字典取得 → Items.Replace(oldItem, newItem) 在集合锁内
			// 定位并替换（原 ReplaceWhere 每事件 O(N) 谓词扫描）；索引缺失（异常态）才退回按路径的旧逻辑
			var replaced = oldItem != null
				? Items.Replace(oldItem, newItem)
				: Items.ReplaceWhere(i => i is FileSystemItem fsi && string.Equals(fsi.FullPath, lookupPath, StringComparison.OrdinalIgnoreCase), newItem);
			if (!replaced) {
				// 找不到旧项（UI 已先行移除）→ 降级按路径键"查重+添加"，保证新条目一定进列表（幂等）
				// v1.2.9 收尾（索引孤儿修正）：接收 AddIfNotExists 的返回值——命中既有同路径项时
				// 返回的是**既有项**（新条目以集合实际持有的对象为准）
				var resolved = Items.AddIfNotExists(newItem);
				if (resolved is FileSystemItem resolvedFs) {
					newItem = resolvedFs;
				}
			}
			// v1.2.9（搁置项 2）：索引同步——旧路径条目清理（仅当仍指向旧对象），新路径指向集合实际持有的项
			if (oldItem != null) {
				ItemIndexRemove(oldItem);
			}
			ItemIndexAdd(newItem);
			break;
		}
		case WatcherChangeTypes.Deleted:
			if (oldItem != null) {
				Items.Remove(oldItem);
				ItemIndexRemove(oldItem);  // v1.2.9（搁置项 2）：索引同步
				// SelectedItems 是普通 HashSet<FileListViewItem>，必须与 UI 线程的选择操作
				// （ChangeSelection / Sleep / LoadDirectoryAsync 的 Add/Remove/Clear）归一到
				// 同一线程读写（B1-12）：原先在此直接 Remove，与 UI 的选中操作并发会静默
				// 损坏 HashSet 内部状态（桶链断裂、计数错乱，最坏情况后续枚举死循环 →
				// UI 卡死），且不抛异常无从排查。remove 与"刷新选中统计"合并到同一个
				// UI 回调；oldItem 为该分支局部变量，闭包捕获安全
				RunOnUiThread(() => {
					SelectedItems.Remove(oldItem);
					UpdateFileUI();
				});
			}
			break;
		}
	}

	// v1.3.8（结构性 P2 修复）：**删除终结器**。
	// 原实现有一个 ~FileTabViewModel() 只做 ClipboardChanged 退订，而 Dispose() 已做同样退订
	// 并调用 GC.SuppressFinalize → 终结器只在"漏调 Dispose"时执行，实际价值极低；
	// 代价却是：任何带终结器的对象都会被提升到 Gen2（本类持 Items/watcher/Folder 整张对象图），
	// 明显加重 GC 压力与内存驻留。若确实要抓漏调 Dispose，应改用 Debug.Fail 而非终结器。

	public void Dispose() {
		// 退订静态事件：订阅的是静态事件（生命周期长于本对象），不退订会让
		// 本 ViewModel 及其整张对象图（文件项列表、图标、目录对象）被永久持有。
		// 注意：原先仅在终结器中退订，而本方法调用了 GC.SuppressFinalize → 终结器永不执行
		// → 退订永不发生（每关闭一个标签即泄漏一张对象图）
		DataObjectContent.ClipboardChanged -= OnClipboardChanged;
		watcher.Changed -= Watcher_OnChanged;
		watcher.Error -= Watcher_OnError;
		Items.Clear();
		ItemIndexClear();  // v1.2.9（搁置项 2）：索引与节流表同步清空（否则持引用阻止整图回收）
		watcher.Dispose();
		// 释放当前目录对象（zip 文件夹持有文件流，不释放会一直占用该压缩包）
		if (Folder is IDisposable disposable) {
			disposable.Dispose();
		}
		isDisposed = true;
		// cts 收尾（B1-02）：快照 + 异常隔离。可能与导航交换点对旧实例的处置、
		// 或在途导航的取消调用并发——此处拿到的可能是已处置实例。
		// TryCancelCts 隔离"已处置"竞态；Dispose 本身可重复调用（幂等），无需额外判重。
		// 注意：不将字段置 null——watcher 扫描线程仍会读取 cts.IsCancellationRequested
		// （已处置实例上该属性仍可安全读取，返回取消前状态），置 null 会引入 NRE
		var localCts = cts;
		TryCancelCts(localCts);
		localCts.Dispose();
		// 缩略图任务的 cts 同样要收尾：否则标签关闭后仍留一个未释放的 CTS
		switchIconCts?.Cancel();
		switchIconCts?.Dispose();
		switchIconCts = null;
		// v1.2.1：停止缩放节流定时器（Ctrl+滚轮，v1.2.0 引入）。
		// 若在 200ms 节流窗口内关闭标签，定时器会在已释放的 ViewModel 上触发一次
		// 遗留的 SwitchViewType（写库 + 刷新缩略图）——虽无 UI 影响，但属于释放后的资源活动，必须收尾。
		zoomThrottleTimer?.Stop();
		zoomThrottleTimer = null;
		pendingZoomTarget = null;
		// v1.3.1（P1-8 修复）：预览防抖定时器同样必须收尾 —— 它是 System.Timers.Timer，
		// 关闭标签后若仍在倒计时，会在已释放的 ViewModel 上回调 PreviewRequested，
		// 而订阅方（预览窗格）可能已销毁；定时器本身也持有本对象引用。
		previewDebounceTimer?.Stop();
		previewDebounceTimer?.Dispose();
		previewDebounceTimer = null;
		GC.SuppressFinalize(this);
	}

	/// <summary>
	/// 是否已释放（Dispose 后不得再发起加载，否则 cts 已释放会抛 ObjectDisposedException）
	/// </summary>
	private volatile bool isDisposed;

	/// <summary>
	/// v1.3.2（P1-5）：加载代次。每次 LoadDirectoryAsync 递增；延迟回调据此判断
	/// "我这一代是否已被新一次加载取代"，避免旧加载的结论污染新目录状态。
	/// </summary>
	private int loadGeneration;
}
