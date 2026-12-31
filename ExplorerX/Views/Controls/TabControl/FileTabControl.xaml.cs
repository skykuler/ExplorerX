using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExplorerX.Models;
using ExplorerX.Utils;
using ExplorerX.ViewModels;
using ExplorerX.Views;
using ExplorerX.Win32;
using HandyControl.Interactivity;

namespace ExplorerX.Views.Controls;

[TemplatePart(Name = HeaderPanelKey, Type = typeof(FileTabPanel))]
[TemplatePart(Name = HeaderBorderKey, Type = typeof(Border))]
[TemplatePart(Name = TabBorderKey, Type = typeof(Border))]
[TemplatePart(Name = NewTabButtonKey, Type = typeof(Button))]
[TemplatePart(Name = ContentPanelKey, Type = typeof(Border))]
public partial class FileTabControl {
	#region HandyControl

	private const string HeaderPanelKey = "PART_HeaderPanel";

	private const string HeaderBorderKey = "PART_HeaderBorder";

	/// <summary>
	/// 停靠标签页的区域
	/// </summary>
	private const string TabBorderKey = "PART_TabBorder";

	private const string NewTabButtonKey = "NewTabButton";

	private const string ContentPanelKey = "contentPanel";

	/// <summary>
	///     标签宽度
	/// </summary>
	public static readonly DependencyProperty TabItemWidthProperty = DependencyProperty.Register(
		nameof(TabItemWidth), typeof(double), typeof(FileTabControl), new PropertyMetadata(200d));

	/// <summary>
	///     标签高度
	/// </summary>
	public static readonly DependencyProperty TabItemHeightProperty = DependencyProperty.Register(
		nameof(TabItemHeight), typeof(double), typeof(FileTabControl), new PropertyMetadata(35d));

	public static readonly DependencyProperty TabBorderRootMarginProperty = DependencyProperty.Register(
		nameof(TabBorderRootMargin), typeof(Thickness), typeof(FileTabControl), new PropertyMetadata(default(Thickness)));

	public Thickness TabBorderRootMargin {
		get => (Thickness)GetValue(TabBorderRootMarginProperty);
		set => SetValue(TabBorderRootMarginProperty, value);
	}

	private Border? headerBorder;

	public Border TabBorder { get; private set; }

	public Button NewTabButton { get; private set; }

	public Border ContentPanel { get; private set; }

	/// <summary>
	///     是否为内部操作
	/// </summary>
	internal bool IsInternalAction;

	public FileTabPanel? HeaderPanel { get; private set; }

	/// <summary>
	///     标签宽度
	/// </summary>
	public double TabItemWidth {
		get => (double)GetValue(TabItemWidthProperty);
		set => SetValue(TabItemWidthProperty, value);
	}

	/// <summary>
	///     标签高度
	/// </summary>
	public double TabItemHeight {
		get => (double)GetValue(TabItemHeightProperty);
		set => SetValue(TabItemHeightProperty, value);
	}

	#endregion

	/// <summary>
	/// 获取当前被聚焦的TabControl，只要窗口存在就不为null
	/// </summary>
	public static FileTabControl? FocusedTabControl { get; private set; }

	private static FileTabControl? mouseOverTabControl;

	/// <summary>
	/// 当前鼠标正在其上的 FileTabControl；未悬停/已关闭（null）时回退 <see cref="FocusedTabControl"/>。
	/// v1.4.7（PF-005）：原注释承诺"没有就返回 FocusedTabControl"，但实现是自动属性、无回退——修正为带兜底的属性
	/// </summary>
	public static FileTabControl? MouseOverTabControl {
		get => mouseOverTabControl ?? FocusedTabControl;
		private set => mouseOverTabControl = value;
	}

	/// <summary>
	/// v1.4.7（PF-005）：解析"当前窗格"的唯一入口——优先级：键盘焦点元素所在窗格 &gt; FocusedTabControl &gt; MouseOverTabControl。
	/// 原实现"当前窗格"有四个来源（FocusedTabControl / MouseOverTabControl / TabControlProvider(OwnerTabControl 快照) /
	/// MainWindow.GetKeyboardTargetTab），语义不一，F-005 / F-020 / PF-004 都是这一族的漏网点
	/// </summary>
	public static FileTabControl? ResolveCurrentTabControl() {
		if (Keyboard.FocusedElement is DependencyObject focused) {
			var focusedTabControl = focused.FindAncestor<FileTabControl>();
			if (focusedTabControl != null) {
				return focusedTabControl;
			}
		}
		return FocusedTabControl ?? MouseOverTabControl;
	}

	/// <summary>
	/// 所有的TabControl，一个分屏一个
	/// </summary>
	private static readonly List<FileTabControl> TabControls = new();

	/// <summary>
	/// 标签页
	/// </summary>
	public ObservableCollection<FileTabViewModel> TabItems { get; } = new();

	// internal：FileTabItem.Close/CloseOtherItems 移除 tab 时也要清理，否则 FileViewGrid 随静态字典永久泄漏
	internal static readonly Dictionary<FileTabViewModel, FileViewGrid> CachedViews = new();

	public new static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
		nameof(SelectedIndex), typeof(int), typeof(FileTabControl), new PropertyMetadata(0, SelectedIndexProperty_OnChanged));

	/// <summary>
	/// 在这里关闭虚拟化
	/// </summary>
	/// <param name="d"></param>
	/// <param name="e"></param>
	/// <exception cref="NotImplementedException"></exception>
	private static void SelectedIndexProperty_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var tabControl = (FileTabControl)d;
		var index = (int)e.NewValue;
		if (index == -1) {
			tabControl.ContentPanel.Child = null;
			return;
		}
		// 索引校验：OnApplyTemplate 会主动触发一次本回调，
		// 此时 TabItems 可能为空（或索引越界），直接索引会抛 ArgumentOutOfRangeException
		if (index < 0 || index >= tabControl.TabItems.Count) {
			tabControl.ContentPanel.Child = null;
			return;
		}
		var tabViewModel = tabControl.TabItems[index];
		if (!CachedViews.TryGetValue(tabViewModel, out var fileViewGrid)) {
			CachedViews.Add(tabViewModel, new FileViewGrid(tabViewModel, tabControl.ContentPanel));
		} else {
			tabControl.ContentPanel.Child = fileViewGrid;
		}
	}

	public new int SelectedIndex {
		get => (int)GetValue(SelectedIndexProperty);
		set {
			if (TabItems.Count == 0) {
				return;
			}
			if (value < 0) {
				value = 0;
			} else if (value >= TabItems.Count) {
				value = TabItems.Count - 1;
			}
			SetValue(SelectedIndexProperty, value);
		}
	}

	/// <summary>
	/// 当前选中的标签页；没有任何标签时返回 null。
	/// 原实现在无标签时主动 throw IndexOutOfRangeException —— 而"所有标签已关闭"
	/// 是完全可预期的中间态（关闭流程、分屏取消等），用异常表达它会沿着调用链
	/// 一路逃逸（多个调用方是 async void，异常即终止进程）。
	/// 改为返回 null，由调用方判空处理
	/// </summary>
	public FileTabViewModel? SelectedTab {
		get {
			if (TabItems.Count == 0) {
				return null;
			}
			var index = SelectedIndex;
			if (index < 0 || index >= TabItems.Count) {  // 原 >：index==Count 时 TabItems[index] 越界
				return TabItems[0];
			}
			return TabItems[index];
		}
	}

	public MainWindow MainWindow { get; }

	public SplitGrid OwnerSplitGrid { get; set; }

	public static readonly DependencyProperty CanMove2NewWindowProperty = DependencyProperty.Register(
		nameof(CanMove2NewWindow), typeof(bool), typeof(FileTabControl), new PropertyMetadata(default(bool)));

	public bool CanMove2NewWindow {
		get => (bool)GetValue(CanMove2NewWindowProperty);
		set => SetValue(CanMove2NewWindowProperty, value);
	}

	public static readonly DependencyProperty CanSplitScreenProperty = DependencyProperty.Register(
		nameof(CanSplitScreen), typeof(bool), typeof(FileTabControl), new PropertyMetadata(default(bool)));

	public bool CanSplitScreen {
		get => (bool)GetValue(CanSplitScreenProperty);
		set => SetValue(CanSplitScreenProperty, value);
	}

#pragma warning disable CS8618
	public FileTabControl(MainWindow mainWindow, SplitGrid ownerSplitGrid, FileTabViewModel? tab) {
#pragma warning restore CS8618
		MainWindow = mainWindow;
		OwnerSplitGrid = ownerSplitGrid;
		DataContext = this;
		CommandBindings.Add(new CommandBinding(ControlCommands.TabCommand, OnTabCommand));
		TabControls.Add(this);
		TabItems.CollectionChanged += OnTabItemsCollectionChanged;
		FocusedTabControl ??= this;
		MouseOverTabControl ??= this;

		InitializeComponent();
		if (tab != null) {
			TabItems.Add(tab);
		}
	}

	public async Task StartUpLoad(params string[]? startupPaths) {
		if (startupPaths == null || startupPaths.Length == 0) {
			await OpenPathInNewTabAsync(null);
		} else {
			foreach (var path in startupPaths) {
				await OpenPathInNewTabAsync(path);
			}
		}
		if (TabItems.Count == 0) {
			await OpenPathInNewTabAsync(null);
		}
	}

	/// <summary>
	/// 关闭整个TabControl并释放资源
	/// </summary>
	public void Close() {
		foreach (var tab in TabItems) {
			CachedViews.Remove(tab);
			tab.Dispose();
		}
		TabItems.Clear();
		TabControls.Remove(this);
		UpdateFocusedTabControl();
		// B2-09: do NOT persist pinned paths here. On window close, MainWindow.OnClosed has already
		// removed this window from MainWindow.All (All.Remove runs before SplitGrid.Close), so saving
		// here would rebuild the set from the REMAINING windows only - wiping this window's pinned
		// memory in single-window sessions. Pinned state is persisted incrementally instead:
		// PinTab/UnpinTab, OnItemsChanged(Remove), CloseOtherItems and FileTabItem.Close.
	}

	/// <summary>
	/// 关闭标签页
	/// </summary>
	/// <param name="tab"></param>
	/// <summary>
	/// 关闭标签页。
	/// async void 必须自带异常保护：HandleTabClosing 内部会弹确认框、释放标签资源
	/// （zip 文件流、监视器、数据库连接等），任一环节异常都会从 async void 逃逸 →
	/// DispatcherUnhandledException → App 设 Handled=false → 进程终止。
	/// 用户表现为"点 × 关标签，程序直接消失"。
	/// </summary>
	public async void CloseTab(FileTabViewModel tab) {
		if (!TabItems.Contains(tab)) {
			return;
		}
		try {
			if (await HandleTabClosing(tab)) {
				CachedViews.Remove(tab);
				// await 后索引可能已变化（期间其他 tab 被关闭），重新定位避免错删
				var newIndex = TabItems.IndexOf(tab);
				if (newIndex != -1) {
					TabItems.RemoveAt(newIndex);
				}
			}
		} catch (Exception ex) {
			App.Log("[FileTabControl] 关闭标签页失败: " + ex.Message);
			ContentDialog.Error(ex.Message);
		}
	}

	/// <summary>
	/// 将标签页移动到新窗口，要求自己至少有两个以上的tab或者已经分屏了
	/// </summary>
	/// <param name="tab"></param>
	public void MoveTabToNewWindow(FileTabViewModel tab) {
		try {
			if (TabItems.Count <= 1 && !OwnerSplitGrid.AnySplitScreen) {
				return;
			}
			var index = TabItems.IndexOf(tab);
			if (index == -1) {
				return;
			}
			var newWindow = new MainWindow(null, false);
			TabItems.RemoveAt(index);
			if (TabItems.Count == 0) {
				TabControls.Remove(this);
				OwnerSplitGrid.CancelSplit();
				UpdateFocusedTabControl();
				MouseOverTabControl = FocusedTabControl;
			}
			newWindow.SplitGrid.FileTabControl.TabItems.Add(tab);
			// B2-09: persist after the move - removing the tab from the source list fired
			// OnItemsChanged before it was re-added here, so without this the (possibly pinned)
			// tab would be missing from the pinned memory until the next pin-affecting event
			PersistPinnedPaths();
			newWindow.Show();
			newWindow.BringToFront();
			// B2-32: the new window is in the foreground now - rebuild the static focus pointer,
			// otherwise later IPC / second-instance forwarding would open paths in the old
			// background window (FocusedTabControl would still point at it)
			UpdateFocusedTabControl();
		} catch (Exception ex) {
			// B2-06: keep the failure inside the command chain (log + notify, never rethrow)
			App.Log("[FileTabControl] 移动到新窗口失败: " + ex.Message);
			ContentDialog.Error(ex.Message);
		}
	}

	public async Task OpenPathInNewTabAsync(string? path, string? selectedPath = null) {
		var newTabIndex = Math.Max(Math.Min(SelectedIndex + 1, TabItems.Count), 0);
		var item = new FileTabViewModel(this);
		TabItems.Insert(newTabIndex, item);
		SelectedIndex = newTabIndex;
		// SelectedTab 在无标签时返回 null（并发关闭的瞬态），需判空
		var selected = SelectedTab;
		if (selected == null || !await selected.LoadDirectoryAsync(path, true, selectedPath)) {
			if (TabItems.Count > 1) {
				TabItems.Remove(item);
				// 移除加载失败的新标签时必须同步清理静态视图缓存并释放 ViewModel：
				// ① CachedViews 是静态字典，会永久持有该标签的 FileViewGrid；
				// ② FileTabViewModel 订阅了静态剪贴板事件，不退订（Dispose 才退订）会让整张
				//    对象图（文件项、图标、目录对象）被钉死。
				// 用户只要打开一个不存在的路径即可稳定复现这处泄漏
				CachedViews.Remove(item);
				item.Dispose();
			}
			return;
		}
		// 该路径曾被固定过（跨会话记忆）→ 打开时自动恢复固定状态
		if (!string.IsNullOrEmpty(path)) {
			var pinnedPaths = Settings.LoadPinnedTabPaths();
			if (pinnedPaths.Length > 0 && pinnedPaths.Contains(path, StringComparer.OrdinalIgnoreCase)) {
				PinTab(item);
			}
		}
	}

	/// <summary>
	/// 保存当前所有已固定标签的路径（跨窗口汇总，用于跨会话恢复固定状态）
	/// </summary>
	internal static void PersistPinnedPaths() {
		try {
			var paths = new List<string>();
			foreach (var window in MainWindow.AllWindows) {
				foreach (var tabControl in window.SplitGrid) {
					foreach (var tab in tabControl.TabItems) {
						if (tab.IsPinned && tab.PathType != PathType.Home && !string.IsNullOrEmpty(tab.FullPath)) {
							paths.Add(tab.FullPath);
						}
					}
				}
			}
			Settings.SavePinnedTabPaths(paths);
		} catch {
			// 持久化失败不影响本次会话内的固定状态
		}
	}

	protected override void OnPreviewMouseUp(MouseButtonEventArgs e) {
		switch (e.ChangedButton) {
		case MouseButton.XButton1:  // 鼠标侧键返回
			SelectedTab?.GoBackAsync();
			break;
		case MouseButton.XButton2:
			SelectedTab?.GoForwardAsync();
			break;
		}
		base.OnPreviewMouseUp(e);
	}

	protected override void OnGotFocus(RoutedEventArgs e) {
		FocusedTabControl = this;
		base.OnGotFocus(e);
	}

	/// <summary>
	/// 当前TabControl被关闭时，寻找下一个聚焦的TabControl
	/// </summary>
	private static void UpdateFocusedTabControl() {
		if (TabControls.Count == 0) {
			MouseOverTabControl = FocusedTabControl = null;
			return;
		}
		var focused = TabControls.FirstOrDefault(tc => tc.IsFocused);
		if (focused != null) {
			MouseOverTabControl = FocusedTabControl = focused;
		} else {
			focused = TabControls.FirstOrDefault(tc => tc.MainWindow.IsFocused);
			MouseOverTabControl = FocusedTabControl = focused ?? TabControls[0];
		}
	}
	
	private async void OnTabCommand(object sender, ExecutedRoutedEventArgs e) {
		try {
			// B2-12 / v1.4.6 修复：TabCommand 命令目标解析。
			// v1.4.5 诊断版 UIA 复测定案（证据：QA_脚本\diag_v145\app\Data\app.log，
			// "入口 Param=Duplicate OriginalSource=FileTabItem DataContext=FileTabViewModel
			// → 匹配失败 静默return"），转换机制如下：
			//   hc:ControlCommands.TabCommand 是 RoutedCommand（HC 全库无处理点，唯一
			//   CommandBinding 注册在本控件构造函数），MenuItem 未设 CommandTarget 时 WPF
			//   以 Keyboard.FocusedElement 为路由起点——而 FileTabItem.OnMouseRightButtonDown
			//   在标签上右键时调用了 Focus()（FileTabItem.cs），Keyboard.FocusedElement
			//   即该 FileTabItem，命令从标签容器直接冒泡到本控件的 CommandBinding。
			//   B2-12 原注释"wpf resolves the command target to the MenuItem itself"有误。
			// 故源 tab 解析需兼容两种形态：
			//   形态 A（实测）：OriginalSource = FileTabItem，其 DataContext = FileTabViewModel；
			//   形态 B（B2-12 原假设）：OriginalSource = MenuItem 且其 DataContext = FileTabItem
			//   （ContextMenu.DataContext = this，见 FileTabItem.OnApplyTemplate）。
			var tabItem = e.OriginalSource switch {
				FileTabItem sourceTabItem => sourceTabItem,
				MenuItem { DataContext: FileTabItem menuTabItem } => menuTabItem,
				_ => null
			};
			if (tabItem?.DataContext is not FileTabViewModel tab) {
				// v1.4.6：解析失败不再纯静默，留正常格式日志便于未来排查
				App.Log($"[FileTabControl] 标签命令解析失败 Param={e.Parameter} OriginalSource={e.OriginalSource?.GetType().Name} DataContext={(e.OriginalSource as FrameworkElement)?.DataContext?.GetType().Name ?? "<null>"}");
				return;
			}
			switch (e.Parameter) {
			case "Duplicate":
				await OpenPathInNewTabAsync(tab.FullPath);
				break;
			case "Move2NewWindow":
				MoveTabToNewWindow(tab);
				break;
			case "SplitLeft":
				if (OwnerSplitGrid.Split(tab, SplitOrientation.Left)) {
					TabItems.Remove(tab);
				}
				break;
			case "SplitRight":
				if (OwnerSplitGrid.Split(tab, SplitOrientation.Right)) {
					TabItems.Remove(tab);
				}
				break;
			case "SplitBottom":
				if (OwnerSplitGrid.Split(tab, SplitOrientation.Bottom)) {
					TabItems.Remove(tab);
				}
				break;
			}
		} catch (Exception ex) {
			// B2-06: this is an async void handler; an escaping exception would reach
			// DispatcherUnhandledException (App sets Handled=false) and kill the process
			App.Log("[FileTabControl] 标签菜单命令执行失败: " + ex.Message);
			ContentDialog.Error(ex.Message);
		}
	}

	/// <summary>
	/// 当一个Tab被移动到别的TabControl上时触发
	/// </summary>
	/// <param name="tab"></param>
	internal void HandleTabMoved(FileTabViewModel tab) {
		if (TabItems.Count == 0) {  // 如果移走的是最后一个，那就要关闭当前的了
			TabControls.Remove(this);
			if (OwnerSplitGrid.AnySplitScreen) {
				OwnerSplitGrid.CancelSplit();
			} else {  // 说明就剩这一个Tab了
				MainWindow.Close();
			}
			UpdateFocusedTabControl();
			MouseOverTabControl = FocusedTabControl;
		}
		tab.PlayTabAnimation = true;
	}

	/// <summary>
	/// 点"+"新建标签页。加异常保护：OpenPathInNewTabAsync 走完整加载流程，
	/// 异常从 async void 逃逸即终止进程
	/// </summary>
	private async void NewTabButton_OnClick(object sender, RoutedEventArgs e) {
		try {
			await OpenPathInNewTabAsync(null);
		} catch (Exception ex) {
			App.Log("[FileTabControl] 新建标签页失败: " + ex.Message);
			ContentDialog.Error(ex.Message);
		}
	}

	/// <summary>
	/// 当tab关闭的时候，根据用户选择或者设置来决定是否关闭
	/// </summary>
	/// <param name="tab"></param>
	/// <returns>是否关闭</returns>
	internal async Task<bool> HandleTabClosing(FileTabViewModel tab) {
		if (TabItems.Count <= 1) {
			if (OwnerSplitGrid.AnySplitScreen) {
				tab.Dispose();
				TabItems.Remove(tab);  // B2-09: persist the pinned set without this (possibly pinned) tab
				TabControls.Remove(this);
				OwnerSplitGrid.CancelSplit();
				UpdateFocusedTabControl();
				MouseOverTabControl = FocusedTabControl;
			} else {  // 说明就剩这一个Tab了
				switch (Settings.Current[Settings.CommonSettings.WhenCloseTheLastTab].AsInt32()) {
				case 1:
					tab.Dispose();
					TabItems.Remove(tab);  // B2-09: fires OnItemsChanged -> persist while the window is still in All
					TabControls.Remove(this);
					UpdateFocusedTabControl();
					MouseOverTabControl = FocusedTabControl;
					MainWindow.Close();
					return true;
				case 2:
					if (SelectedTab is { } homeTab1) {
						await homeTab1.LoadDirectoryAsync(null);
					}
					return false;
				default:
					var content = new ContentDialogContentWithCheckBox {
						Content = "#YouClosedTheLastTab".L()
					};
					var result = new ContentDialog {
						Title = "Tip".L(),
						Content = content,
						PrimaryButtonText = "CloseWindow".L(),
						CancelButtonText = "BackToHome".L()
					}.Show(MainWindow);
					if (content.IsChecked) {
						Settings.Current[Settings.CommonSettings.WhenCloseTheLastTab].Value = result == ContentDialog.ContentDialogResult.Primary ? 1 : 2;
					}
					if (result == ContentDialog.ContentDialogResult.Primary) {
						tab.Dispose();
						TabItems.Remove(tab);  // B2-09: same as case 1 - persist before the window closes
						TabControls.Remove(this);
						UpdateFocusedTabControl();
						MouseOverTabControl = FocusedTabControl;
						MainWindow.Close();
						return true;
					}
					if (SelectedTab is { } homeTab2) {
						await homeTab2.LoadDirectoryAsync(null);
					}
					return false;
				}
			}
		} else {
			tab.Dispose();
		}
		return true;
	}

	/// <summary>
	/// v1.4.7（PF-020）：取当前拖拽的文件路径列表——优先读窗口级静态缓存 <see cref="DataObjectContent.Drag"/>
	/// （由 Preview 隧道事件在进入窗口时解析一次建立，与列表路径同口径），避免标签栏每次 DragOver 都做
	/// 跨进程 e.Data.GetData(FileDrop)（0.1–2ms/次 × 40–60 次/秒）。缓存未建立（如 Harmony 补丁降级）时回退现场读取
	/// </summary>
	private static string[]? GetDraggedFileList(DragEventArgs e) {
		var cached = DataObjectContent.Drag;
		if (cached != null) {
			return cached.Type == DataObjectType.FileDrop ? cached.Data as string[] : null;
		}
		return e.Data.GetData(DataFormats.FileDrop) as string[];
	}

	private static bool CanDragDrop(DragEventArgs e, FileTabViewModel vm) {
		if (vm.PathType == PathType.Home) {
			e.Effects = DragDropEffects.None;
			e.Handled = true;
			return false;
		}
		if (e.Effects.HasFlag(DragDropEffects.Move) && GetDraggedFileList(e) is { Length: > 0 } fileList) {
			if (Path.GetDirectoryName(fileList[0]) == vm.FullPath) {  // 相同文件夹禁止移动
				e.Effects = DragDropEffects.None;
				e.Handled = true;
				return false;
			}
		}
		return true;
	}

	private static void TabBorder_OnDragEnter(object s, DragEventArgs e) {
		e.Handled = true;
		var dragFilesPreview = DragFilesPreview.Singleton;
		if (GetDraggedFileList(e) is { Length: > 0 } fileList) {
			var folderList = fileList.Where(Directory.Exists).ToImmutableList();
			if (folderList.Count > 0) {
				dragFilesPreview.OperationText = "DragOpenInNewTab".L();
				dragFilesPreview.Destination = folderList[0];
				dragFilesPreview.DragDropEffect = DragDropEffects.All;
				return;
			}
		}
		dragFilesPreview.DragDropEffect = DragDropEffects.None;
	}

	internal static void TabItem_OnDrag(FileTabItem fileTabItem, DragEventArgs args) {
		var tab = (FileTabViewModel)fileTabItem.DataContext;
		if (!CanDragDrop(args, tab)) {
			return;  // reject path: CanDragDrop already set Effects=None + Handled
		}
		var dragFilesPreview = DragFilesPreview.Singleton;
		dragFilesPreview.Destination = tab.FullPath;
		// B2-11: show the action a drop here really performs (move into this folder). The stale
		// "open in new tab" text set by TabBorder_OnDragEnter matched neither actual action.
		dragFilesPreview.OperationText = "DragMoveTo".L();
		// B2-11: stop the bubble here so the tab-bar area handlers (PART_TabBorder) do not process
		// the same DragEnter/DragOver/Drop a second time
		args.Handled = true;
	}

	/// <summary>
	/// 拖文件夹到标签栏空白处：逐个在新标签页打开。
	/// 加异常保护：单个路径加载失败不应中断其余路径，更不应从 async void 逃逸终止进程
	/// </summary>
	private async void TabBorder_OnDrop(object s, DragEventArgs e) {
		// v1.3.7（P2 修复）：`e.Data.GetData(...)` 在拖放源挂起/数据格式损坏时会抛 COMException，
		// 而它原先在 try 之外 —— 会从 async void 逃逸成未处理异常（进程终止）。
		// 主路径（逐个打开）已有 try，此处补上外层边界。
		try {
			if (e.OriginalSource is FileTabItem) {
				return;  // B2-11: already handled by TabItem_OnDrop (belt-and-braces)
			}
			if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } fileList) {
				return;
			}
			foreach (var folderPath in fileList.Where(Directory.Exists)) {
				try {
					await OpenPathInNewTabAsync(folderPath);
				} catch (Exception ex) {
					App.Log("[FileTabControl] 拖入标签栏打开失败: " + folderPath + " - " + ex.Message);
				}
			}
		} catch (Exception ex) {
			App.Log("[FileTabControl] 拖放处理异常（已隔离，不影响进程）: " + ex);
		}
	}

	internal static void TabItem_OnDrop(FileTabItem fileTabItem, DragEventArgs args) {
		var tab = (FileTabViewModel)fileTabItem.DataContext;
		if (!CanDragDrop(args, tab)) {
			return;
		}
		_ = FileUtils.HandleDrop(DataObjectContent.Parse(args.Data), tab.FullPath, args.Effects.GetActualEffect());
		// B2-11: without Handled, Drop bubbles to PART_TabBorder and opens the folder in a new
		// tab as a second action (the "move + open new tab" double action)
		args.Handled = true;
	}

	protected override void OnMouseEnter(MouseEventArgs e) {
		MouseOverTabControl = this;
		base.OnMouseEnter(e);
	}

	/// <summary>
	/// 更新Tab的菜单：是否可分屏和是否可以移动到新窗口
	/// </summary>
	public void UpdateTabContextMenu() {
		var canSplitScreen = TabItems.Count > 1;
		CanSplitScreen = canSplitScreen;
		CanMove2NewWindow = canSplitScreen || OwnerSplitGrid.AnySplitScreen;
	}

	/// <summary>
	/// v1.4.7（PF-001）：标签移入本窗格（分屏/跨窗格拖动/移动到新窗口）时回填 OwnerTabControl——
	/// 原 OwnerTabControl 是构造期 get-only 快照，标签换窗格后 OpenInNewTab/Rename/Paste/ShowMore/
	/// ContentDialog Owner 等仍指向旧窗格（幽灵条目/命令打错窗格）
	/// </summary>
	private void OnTabItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) {
		UpdateTabContextMenu();
		if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null) {
			foreach (var newItem in e.NewItems) {
				if (newItem is FileTabViewModel tab && !ReferenceEquals(tab.OwnerTabControl, this)) {
					tab.OwnerTabControl = this;
				}
			}
		}
	}

	#region HandyControl

	protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e) {
		base.OnItemsChanged(e);

		if (HeaderPanel == null) {
			IsInternalAction = false;
			return;
		}

		if (IsInternalAction) {
			IsInternalAction = false;
			return;
		}

		switch (e.Action) {
		case NotifyCollectionChangedAction.Add: {
			// v1.4.7（PF-038）：只为新增项做 Measure + FileTabPanel 绑定；已存在项仅在尚未绑定
			// （FileTabPanel == null）时补一次——原实现每加 1 个标签就对全部已存在标签重新
			// ContainerFromIndex+Measure+赋值（开 10 个标签累计 45 次多余 Measure，O(N²) 累计）
			if (e.NewItems != null) {
				foreach (var newItem in e.NewItems) {
					if (ItemContainerGenerator.ContainerFromItem(newItem) is FileTabItem newTabItem) {
						newTabItem.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
						newTabItem.FileTabPanel = HeaderPanel;
					}
				}
			}
			// 已存在项：仅补未绑定的（遇到未生成的容器即停，保持原语义；用 break 而非 return，
			// 保证方法末尾的 headerBorder?.InvalidateMeasure()/IsInternalAction 复位仍然执行）
			for (var i = 0; i < Items.Count; i++) {
				if (ItemContainerGenerator.ContainerFromIndex(i) is not FileTabItem item) {
					break;
				}
				if (item.FileTabPanel != null) {
					continue;
				}
				item.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
				item.FileTabPanel = HeaderPanel;
			}
			break;
		}
		case NotifyCollectionChangedAction.Remove:
			if (Items.Count > 0 && TabIndex >= Items.Count) {
				TabIndex = Items.Count - 1;
			}
			PersistPinnedPaths();  // 关闭（移除了）标签后同步固定状态
			break;
		}

		headerBorder?.InvalidateMeasure();
		IsInternalAction = false;
	}

	public override void OnApplyTemplate() {
		base.OnApplyTemplate();
		HeaderPanel = (FileTabPanel)GetTemplateChild(HeaderPanelKey)!;
		TabBorder = (Border)GetTemplateChild(TabBorderKey)!;
		TabBorder.MouseEnter += TabBorder_OnMouseEnter;
		TabBorder.DragEnter += TabBorder_OnDragEnter;
		TabBorder.DragOver += (_, e) => e.Handled = true;
		TabBorder.Drop += TabBorder_OnDrop;
		headerBorder = (Border)GetTemplateChild(HeaderBorderKey)!;
		NewTabButton = (Button)GetTemplateChild(NewTabButtonKey)!;
		ContentPanel = (Border)GetTemplateChild(ContentPanelKey)!;
		SelectedIndexProperty_OnChanged(this, new DependencyPropertyChangedEventArgs(SelectedIndexProperty, 0, 0));
	}

	private void TabBorder_OnMouseEnter(object sender, MouseEventArgs e) {
		if (FileTabItem.DraggingFileTab != null) {
			FileTabItem.DragTabDestination = this;
			if (!Items.Contains(FileTabItem.DraggingFileTab.DataContext)) {
				var mouseDownPoint = e.GetPosition(TabBorder);
				var list = GetActualList();
				double tabWidth;
				var newCount = list.Count + 1;
				if (newCount * TabItemWidth > TabBorder.ActualWidth) {
					tabWidth = TabBorder.ActualWidth / newCount;
				} else {
					tabWidth = TabItemWidth;
				}
				var insertIndex = Math.Max(Math.Min((int)(mouseDownPoint.X / tabWidth), list.Count), 0);
				var newTab = FileTabItem.DraggingFileTab;
				list.Insert(insertIndex, newTab.DataContext);
				SelectedIndex = insertIndex;
				newTab.StartDrag(TabBorder, mouseDownPoint, insertIndex);
			}
			// B2-10: null guard (static frame lifetime is not synchronized with this event).
			// Note: "DragFrame?.Continue = false" is not valid C# (null-conditional cannot be an
			// assignment target), hence the explicit pattern check.
			if (FileTabItem.DragFrame is { } dragFrame) {
				dragFrame.Continue = false;
			}
		}
	}

	internal void CloseOtherItems(FileTabItem? currentItem) {
		var actualItem = currentItem != null ? ItemContainerGenerator.ItemFromContainer(currentItem) : null;

		var list = GetActualList();
		IsInternalAction = true;

		for (var i = 0; i < Items.Count; i++) {
			var item = list[i];
			if (!Equals(item, actualItem) && item != null) {
				if (item is FileTabViewModel { IsPinned: true }) {
					continue;  // 固定的标签页不被"关闭其他"关闭（与主流浏览器一致）
				}
				if (ItemContainerGenerator.ContainerFromItem(item) is not FileTabItem tabItem) {
					continue;
				}
				tabItem.ViewModel.Dispose();
				CachedViews.Remove((FileTabViewModel)item);  // 防静态字典泄漏 FileViewGrid（GetActualList 返回非泛型 IList，item 是 object）
				list.Remove(item);
				i--;
			}
		}

		SetCurrentValue(SelectedIndexProperty, Items.Count == 0 ? -1 : 0);
		PersistPinnedPaths();  // 内部操作跳过了集合变化通知，这里同步固定状态
	}

	/// <summary>
	/// 标签被选中时：刷新活跃时间并唤醒休眠中的标签
	/// </summary>
	protected override void OnSelectionChanged(SelectionChangedEventArgs e) {
		base.OnSelectionChanged(e);
		if (e.AddedItems.Count > 0 && e.AddedItems[0] is FileTabViewModel viewModel) {
			viewModel.LastActiveTime = DateTime.Now;
			if (viewModel.IsSleeping) {
				_ = viewModel.WakeUpAsync();
			}
		}
	}

	/// <summary>
	/// 固定标签页：标记为固定并移动到所有固定标签之后（保持在最左侧区域）
	/// </summary>
	internal void PinTab(FileTabViewModel viewModel) {
		if (viewModel.IsPinned || !Items.Contains(viewModel)) {
			return;
		}
		viewModel.IsPinned = true;
		MoveToPinnedRegion(viewModel);
		App.Log("[Pin] 标签已固定: " + (viewModel.PathType == PathType.Home ? "(主页)" : viewModel.FullPath));
		PersistPinnedPaths();
	}

	/// <summary>
	/// 取消固定：清除标记并移动到固定区域之后（第一个未固定位置）
	/// </summary>
	internal void UnpinTab(FileTabViewModel viewModel) {
		if (!viewModel.IsPinned || !Items.Contains(viewModel)) {
			return;
		}
		viewModel.IsPinned = false;
		MoveToPinnedRegion(viewModel);
		App.Log("[Pin] 已取消固定: " + (viewModel.PathType == PathType.Home ? "(主页)" : viewModel.FullPath));
		PersistPinnedPaths();
	}

	/// <summary>
	/// 把标签移动到"固定区"与"普通区"的分界处：
	/// 固定标签落到最后一个固定标签之后，普通标签落到第一个普通位置。
	/// </summary>
	private void MoveToPinnedRegion(FileTabViewModel viewModel) {
		var list = GetActualList();
		var index = list.IndexOf(viewModel);
		if (index < 0) {
			return;
		}
		// 计算目标位置：按当前固定状态决定分界点
		var target = 0;
		for (var i = 0; i < list.Count; i++) {
			if (i == index) {
				continue;
			}
			if (list[i] is FileTabViewModel { IsPinned: true }) {
				target = i + 1;
			}
		}
		if (target > index) {
			target--;  // 移除自身后目标索引前移
		}
		if (target != index) {
			IsInternalAction = true;
			list.RemoveAt(index);
			if (target > list.Count) {
				target = list.Count;
			}
			list.Insert(target, viewModel);
		}
		// 无论位置是否变化都必须刷新布局：固定/取消固定会改变该标签的宽度，
		// 若只在发生位置移动时刷新，则"单标签"或"已处于正确位置"时宽度不会更新
		HeaderPanel?.InvalidateMeasure();
	}

	internal IList GetActualList() {
		IList list;
		if (ItemsSource is IList iList) {
			list = iList;
		} else {
			list = Items;
		}

		return list;
	}

	protected override bool IsItemItsOwnContainerOverride(object item) {
		return item is FileTabItem;
	}

	protected override DependencyObject GetContainerForItemOverride() {
		return new FileTabItem();
	}


	// https://stackoverflow.com/questions/11703833/dragmove-and-maximize
	private Point? dragPoint;

	private void TabBorder_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
		if (e.ClickCount == 2) {
			if (MainWindow.ResizeMode is not ResizeMode.CanResize and not ResizeMode.CanResizeWithGrip) {
				return;
			}

			MainWindow.WindowState = MainWindow.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
		} else {
			if (MainWindow.WindowState == WindowState.Maximized) {
				dragPoint = e.GetPosition(null);
			}
			MainWindow.DragMove();
		}
	}

	private void TabBorder_OnMouseMove(object sender, MouseEventArgs e) {
		if (dragPoint.HasValue) {
			Win32Interop.GetCursorPos(out var point);

			MainWindow.Left = (point.x - dragPoint.Value.X * MainWindow.Width / MainWindow.ActualWidth);
			MainWindow.Top = point.y - dragPoint.Value.Y;
			dragPoint = null;

			MainWindow.WindowState = WindowState.Normal;

			MainWindow.DragMove();
		}
	}

	private void TabBorder_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e) {
		dragPoint = null;
	}
	#endregion

}