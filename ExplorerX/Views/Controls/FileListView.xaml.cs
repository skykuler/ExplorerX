using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ExplorerX.Annotations;
using ExplorerX.Command;
using ExplorerX.Converter;
using ExplorerX.Converter.Grouping;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Models;
using ExplorerX.Models.Enums;
using ExplorerX.Services;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using ExplorerX.Utils.Collections.Internals;
using ExplorerX.ViewModels;
using ExplorerX.Win32;
using HandyControl.Controls;
using HandyControl.Tools;
using GridView = System.Windows.Controls.GridView;
using ScrollViewer = System.Windows.Controls.ScrollViewer;

namespace ExplorerX.Views.Controls; 

/// <summary>
/// 要能够响应鼠标事件，处理点选、框选、拖放、重命名和双击
/// </summary>
public partial class FileListView : INotifyPropertyChanged {
	/// <summary>
	/// 正在拖放的路径列表
	/// </summary>
	private static string[]? draggingPaths;

	/// <summary>
	/// 正在拖放的路径集合（供 O(1) 命中判断）。
	/// OnDragOver 随鼠标移动高频触发，原实现每次都用 draggingPaths.Any(...) 线性查找，
	/// 拖拽大量文件（如全选上千项）时会产生明显开销
	/// </summary>
	private static HashSet<string>? draggingPathSet;

	/// <summary>
	/// 设置当前拖拽的路径集合（同时维护数组与查找集合，保持两者一致）
	/// </summary>
	private static void SetDraggingPaths(string[]? paths) {
		draggingPaths = paths is { Length: > 0 } ? paths : null;  // B2-01: empty array -> null (guards draggingPaths[0] in OnDragOver)
		draggingPathSet = paths is { Length: > 0 }
			? new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase)
			: null;
	}

	public new static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
		nameof(ItemsSource), typeof(DispatchedObservableCollection<FileListViewItem>), typeof(FileListView), new PropertyMetadata(ItemsSource_OnChanged));

	private static void ItemsSource_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var fileGrid = (FileListView)d;
		if (e.OldValue is DispatchedObservableCollection<FileListViewItem> oldList) {
			oldList.CollectionChanged -= fileGrid.OnItemsChanged;
		}
		if (e.NewValue is DispatchedObservableCollection<FileListViewItem> newList) {
			newList.CollectionChanged += fileGrid.OnItemsChanged;
			((ItemsControl)fileGrid).ItemsSource = newList;
			fileGrid.listCollectionView = (ListCollectionView)CollectionViewSource.GetDefaultView(newList);
		} else {
			((ItemsControl)fileGrid).ItemsSource = null;
			fileGrid.listCollectionView = null;
		}
	}

	public new DispatchedObservableCollection<FileListViewItem> ItemsSource {
		get => (DispatchedObservableCollection<FileListViewItem>)GetValue(ItemsSourceProperty);
		set => SetValue(ItemsSourceProperty, value);
	}

	public FileTabViewModel ViewModel { get; private set; } = null!;

	public static readonly DependencyProperty OwnerWindowProperty = DependencyProperty.Register(
		nameof(OwnerWindow), typeof(MainWindow), typeof(FileListView), new PropertyMetadata(default(MainWindow)));

	public MainWindow OwnerWindow {
		get => (MainWindow)GetValue(OwnerWindowProperty);
		set => SetValue(OwnerWindowProperty, value);
	}

	public delegate void ItemDoubleClickEventHandler(object sender, ItemClickEventArgs e);

	public static readonly RoutedEvent ItemDoubleClickedEvent = EventManager.RegisterRoutedEvent(
		nameof(ItemDoubleClicked), RoutingStrategy.Bubble, typeof(ItemDoubleClickEventHandler), typeof(FileListView));

	public event ItemDoubleClickEventHandler ItemDoubleClicked {
		add => AddHandler(ItemDoubleClickedEvent, value);
		remove => RemoveHandler(ItemDoubleClickedEvent, value);
	}

	public static readonly DependencyProperty FileViewProperty = DependencyProperty.Register(
		nameof(FileView), typeof(FileView), typeof(FileListView), new PropertyMetadata(default(FileView), OnFileViewChanged));

	public FileView FileView {
		get => (FileView)GetValue(FileViewProperty);
		set => SetValue(FileViewProperty, value);
	}

	private ListCollectionView? listCollectionView;

	public double ItemWidth => FileView.ItemWidth <= 0 ? double.NaN : FileView.ItemWidth;

	public double ItemHeight => FileView.ItemHeight <= 0 ? double.NaN : FileView.ItemHeight;

	public Size ActualItemSize => new(double.IsNaN(ItemWidth) ? ActualWidth : ItemWidth + 2d, ItemHeight + 6d);

	public static readonly DependencyProperty FullPathProperty = DependencyProperty.Register(
		nameof(FullPath), typeof(string), typeof(FileListView), new PropertyMetadata(null, OnFullPathChanged));

	private static void OnFullPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var fileDataGrid = (FileListView)d;
		fileDataGrid.isMouseDown = false;
		fileDataGrid.isRectSelecting = false;
		fileDataGrid.isDoubleClicked = false;
		fileDataGrid.isPreparedForRenaming = false;
		// v1.2.9 B2-03：切目录统一复位拖放标志（漏了该项会导致 ScrollIntoView 长期被禁用）
		fileDataGrid.isDragDropping = false;
	}

	public string? FullPath {
		get => (string)GetValue(FullPathProperty);
		set => SetValue(FullPathProperty, value);
	}

	public static readonly DependencyProperty FolderProperty = DependencyProperty.Register(
		nameof(Folder), typeof(FileListViewItem), typeof(FileListView), new PropertyMetadata(default(FileListViewItem)));

	/// <summary>
	/// 当前文件夹，用于空白右键ContextMenu的DataContext
	/// </summary>
	public FileListViewItem Folder {
		get => (FileListViewItem)GetValue(FolderProperty);
		set => SetValue(FolderProperty, value);
	}

	/// <summary>
	/// 文件打开方式列表
	/// v1.4.7（F-007）：由 static 改为实例成员——原静态集合 + XAML x:Static 绑定使多窗口/多标签
	/// 并发右键时互相覆盖"打开方式"菜单内容（竞态守卫 openedContextMenu 只按本实例判断，拦不住跨窗口）。
	/// 现每个 FileListView 各自一份；XAML 经 FileListViewBindingContext 资源按实例绑定
	/// </summary>
	public ObservableCollection<FileAssocItem> FileAssocList { get; } = new();

	public static readonly DependencyProperty MouseItemProperty = DependencyProperty.Register(
		nameof(MouseItem), typeof(FileListViewItem), typeof(FileListView), new PropertyMetadata(default(FileListViewItem)));

	/// <summary>
	/// 鼠标所在的那一项，随着MouseMove事件更新
	/// </summary>
	public FileListViewItem? MouseItem {
		get => (FileListViewItem)GetValue(MouseItemProperty);
		set => SetValue(MouseItemProperty, value);
	}

	/// <summary>
	/// 选择一个文件，参数为string文件名，不含路径
	/// </summary>
	public SimpleCommand SelectCommand { get; }

	public SimpleCommand SwitchViewCommand { get; }

	private readonly FileGridDataGridColumnsConverter columnsConverter;
	private readonly FileGridListBoxTemplateConverter listBoxTemplateConverter;
	private readonly FileListViewItemContextMenuConverter fileListViewItemContextMenuConverter;

	private readonly ItemsPanelTemplate virtualizingWrapPanel, virtualizingStackPanel;

	private ContextMenu? openedContextMenu;
	private ScrollViewer? scrollViewer;

	/// <summary>
	/// v1.2.19（M8）：拖放边缘自动滚动的渐变提示遮罩（模板内元素，见 OnApplyTemplate）。
	/// </summary>
	private Border? dragScrollHintTop;
	private Border? dragScrollHintBottom;

	/// <summary>
	/// v1.2.19（M4）：最近一次 OnDragOver 的时间戳（TickCount64）。
	/// 拖放会话异常结束（Esc 取消/拖到别处释放等）时 OnDragOver 不再到来，
	/// 定时器据此（超时 300ms）停止自动滚动，兜底"取消后列表仍滚动"的残余路径。
	/// </summary>
	private long lastDragOverTick;
	private SimplePanel contentPanel = null!;
	private Border selectionRect = null!;

	public FileListView() {
		DataContextChanged += (_, e) => {
			if (ViewModel != null) {
				ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
			}
			ViewModel = (FileTabViewModel)e.NewValue;
			// 判空：DataContextChanged 可能早于 XAML 解析完成（ContextMenu 尚未建立），
			// 原先的 ContextMenu! 强解引用在此情形下会抛 NullReferenceException
			if (ContextMenu != null) {
				ContextMenu.DataContext = ViewModel;
			}
			if (ViewModel != null) {
				ViewModel.PropertyChanged += OnViewModelPropertyChanged;
			}
			ResetNameColumnAutoFit();
		};
		InitializeComponent();
		((FileListViewBindingContext)Resources["BindingContext"]).FileListView = this;
		ApplyTemplate();
		// v1.2.19（M1）：详细信息视图列头点击排序（资源管理器肌肉记忆）。
		// 列头是模板内元素，事件（Click）会冒泡到本控件，AddHandler 对模板元素同样生效
		AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnColumnHeaderClick));
		SelectCommand = new SimpleCommand(Select);
		SwitchViewCommand = new SimpleCommand(OnSwitchView);
		columnsConverter = (FileGridDataGridColumnsConverter)Resources["ColumnsConverter"];
		listBoxTemplateConverter = (FileGridListBoxTemplateConverter)Resources["ListBoxTemplateConverter"];
		fileListViewItemContextMenuConverter = (FileListViewItemContextMenuConverter)Resources["FileListViewItemContextMenuConverter"];
		((FileGridListBoxTemplateConverter)Resources["ListBoxTemplateConverter"]).FileListView = this;

		virtualizingWrapPanel = (ItemsPanelTemplate)Resources["VirtualizingWrapPanel"];
		virtualizingStackPanel = (ItemsPanelTemplate)Resources["VirtualizingStackPanel"];

		// 每个实例订阅静态方法回调（不捕获实例，无泄漏）；回调读取静态 hoverViewRef（最后悬停的实例）。
		// Loaded/Unloaded 成对：标签切走（Unloaded 退订）再切回（Loaded 重订阅）后悬停预览保持可用。
		// 名称列的宽度监听同样在此成对处理：标签不可见时释放对列对象的强引用，避免 DependencyPropertyDescriptor 造成泄漏
		Loaded += (_, _) => {
			MainWindow.FrequentTimerElapsed += MouseHoverTimerWork;
			if (View is GridView gridView) {
				WatchNameColumn(gridView.Columns);
			}
		};
		Unloaded += (_, _) => {
			MainWindow.FrequentTimerElapsed -= MouseHoverTimerWork;
			UnwatchNameColumn();
			StopDragScroll();  // v1.2.0：视图卸载（标签关闭/切走）时停止拖放自动滚动，避免定时器悬挂
			// v1.3.2（P1-6 修复）：框选自动滚动定时器同样必须停 —— 它每 20ms 触发一次
			// （DispatcherPriority.Input）。若卸载时正处于框选，该定时器会持续空转：
			// 钉住整个 FileListView 及其 ViewModel/文件项集合无法回收，并持续占用 UI 线程。
			timer?.Stop();
			timer = null;
			isRectSelecting = false;
			// v1.4.7（F-023）：宽度变化防抖定时器同样必须停——原实现只停了框选 timer：卸载后 250ms
			// 到点仍会回调（闭包持 this）→ TryAutoFitNameColumn → ApplyAutoFitNameColumnWidth →
			// WatchNameColumn 把 DependencyPropertyDescriptor 重新挂回静态表 → 控件/VM 泄漏。
			// 同时递增 autoFitGeneration，让在途的测量结果作废
			widthChangeAutoFitTimer?.Stop();
			widthChangeAutoFitTimer = null;
			autoFitGeneration++;
		};
		ContextMenuOpening += OnContextMenuOpening;

		// v1.2.12：内联重命名——事件路由（FileNameCell → ViewModel）与"编辑中滚动即提交"
		AddHandler(FileNameCell.CommittedEvent, new RoutedEventHandler(OnNameCellCommitted));
		AddHandler(FileNameCell.CancelledEvent, new RoutedEventHandler(OnNameCellCancelled));
		AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnListScrollChanged));
	}

	/// <summary>
	/// v1.2.12：F2 = 对选中项启动内联重命名（Windows 标准快捷键）。
	/// 编辑中忽略（避免把当前编辑中途切换到另一目标），与 Windows 行为一致
	/// </summary>
	protected override void OnPreviewKeyDown(KeyEventArgs e) {
		base.OnPreviewKeyDown(e);
		if (e.Key == Key.F2 && ViewModel?.RenamingItem == null) {
			var item = ViewModel?.SelectedItems.FirstOrDefault();
			if (item != null) {
				ViewModel!.StartRename(item);
				e.Handled = true;
			}
		}
	}

	/// <summary>
	/// v1.2.12：内联编辑提交（Enter / 失焦）——路由事件自 FileNameCell 冒泡而来
	/// </summary>
	private void OnNameCellCommitted(object sender, RoutedEventArgs e) {
		if (e.OriginalSource is FileNameCell { DataContext: FileListViewItem item }) {
			ViewModel?.CommitRename(item);
		}
	}

	/// <summary>
	/// v1.2.12：内联编辑取消（Esc）——路由事件自 FileNameCell 冒泡而来
	/// </summary>
	private void OnNameCellCancelled(object sender, RoutedEventArgs e) {
		if (e.OriginalSource is FileNameCell { DataContext: FileListViewItem item }) {
			ViewModel?.CancelRename(item);
		}
	}

	/// <summary>
	/// v1.4.3：新建后自动进入编辑的焦点兜底——当前正在编辑的名称单元格若未持有键盘焦点，
	/// 重新聚焦并按进入范围全选。
	/// 背景：新建路径的"进入编辑"（ViewModel.BeginRename）与"菜单关闭焦点恢复/容器生成"
	/// 存在时序竞态，编辑框的首次聚焦可能被随后的焦点迁移覆盖；由 ViewModel 在进入编辑后
	/// 调用本方法消除竞态。
	/// 容器未生成（虚拟化延迟）时不处理：FileNameCell 的 IsRenaming 可见性回调会在
	/// 容器生成时自行聚焦
	/// </summary>
	public void EnsureRenameEditorFocus() {
		if (ViewModel?.RenamingItem is not { } item) {
			return;
		}
		if (ItemContainerGenerator.ContainerFromItem(item) is not System.Windows.Controls.ListViewItem row) {
			return;
		}
		FindDescendant<FileNameCell>(row)?.FocusEditorIfNotFocused();
	}

	/// <summary>v1.4.3：在可视树中向下查找指定类型的第一个后代元素（找不到返回 null）</summary>
	private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject {
		var count = VisualTreeHelper.GetChildrenCount(root);
		for (var i = 0; i < count; i++) {
			if (VisualTreeHelper.GetChild(root, i) is not DependencyObject child) {
				continue;
			}
			if (child is T match) {
				return match;
			}
			if (FindDescendant<T>(child) is { } nested) {
				return nested;
			}
		}
		return null;
	}

	/// <summary>
	/// v1.2.12：编辑中用户滚动列表 → 提交编辑（防止编辑行滚出视口后被虚拟化回收，
	/// 编辑框随容器销毁、焦点无处安放）。
	/// 仅在编辑器已获得键盘焦点时提交：进入编辑时的 ScrollIntoView 属程序滚动，
	/// 发生在聚焦之前，不会误触发
	/// </summary>
	private void OnListScrollChanged(object sender, ScrollChangedEventArgs e) {
		if (ViewModel?.RenamingItem is { } item && e.OriginalSource is ScrollViewer sv && sv.IsKeyboardFocusWithin) {
			ViewModel.CommitRename(item);
		}
	}

	/// <summary>
	/// 键盘菜单键（VK_APPS / Shift+F10）打开菜单时同样应用"完整菜单"设置。
	/// 说明：鼠标右键路径由 OnPreviewMouseUp 处理（可精确判断右键目标项），
	/// 本方法只接管键盘触发（此时 CursorLeft/CursorTop 为 -1），使用当前选中项作为目标，
	/// 避免与鼠标路径重复打开菜单。
	/// </summary>
	private void OnContextMenuOpening(object? sender, ContextMenuEventArgs e) {
		if (!IsFullContextMenuMode()) {
			return;  // 简洁菜单：使用默认菜单
		}
		if (e.CursorLeft >= 0 || e.CursorTop >= 0) {
			return;  // 鼠标触发：已由 OnPreviewMouseUp 处理
		}
		e.Handled = true;
		ShowFullContextMenu(ViewModel?.SelectedItems.FirstOrDefault());
	}

	/// <summary>
	/// 切换视图。
	/// async void 必须自带异常保护：本方法由 SimpleCommand 的命令回调触发，
	/// 异常无法被调用方捕获，会直接抛到 DispatcherUnhandledException，
	/// 而 App 对该事件设 Handled=false → 进程立即终止（用户表现为"点一下程序就没了"）
	/// </summary>
	private async void OnSwitchView(object? e) {
		try {
			if (e is string param && int.TryParse(param, out var type)) {
				await ViewModel.SwitchViewType((ViewSortGroup)type);
			}
		} catch (Exception ex) {
			App.Log("[FileListView] 切换视图失败: " + ex);
			ContentDialog.Error(ex.Message);
		}
	}

	/// <summary>
	/// 用于让SelectionChanged方法判断是不是切换标签页了，如果是就不通知ViewModel改变
	/// </summary>
	private bool isDataContextChanging;

	private static void OnFileViewChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var fileGrid = (FileListView)d;
		if (e.OldValue is FileView oldView) {
			oldView.PropertyChanged -= fileGrid.OnFileViewPropertyChanged;  // 退订旧实例，防止切换 FileView 时累积泄漏
		}
		var fileView = (FileView)e.NewValue;
		fileView.PropertyChanged += fileGrid.OnFileViewPropertyChanged;
	}

	/// <summary>
	/// v1.2.19（M1）：支持点击排序的列头 → 排序组映射。
	/// key 为列头基础文本（与资源串同源，运行时同语言必然一致）；未列入的列（可用空间/总大小/
	/// 文件系统/填充率/路径）点击无动作。
	/// </summary>
	private static readonly Dictionary<string, ViewSortGroup> SortableColumnHeaders = new() {
		[Strings.Resources.Name] = ViewSortGroup.SortByName,
		[Strings.Resources.DateModified] = ViewSortGroup.SortByDateModified,
		[Strings.Resources.Type] = ViewSortGroup.SortByType,
		[Strings.Resources.FileSize] = ViewSortGroup.SortByFileSize,
		[Strings.Resources.DateCreated] = ViewSortGroup.SortByDateCreated
	};

	/// <summary>
	/// v1.2.19（M1）：列头点击 → 排序。复用 SwitchViewCommand（与右键"排序"菜单同一路径，
	/// 含视图持久化与菜单选中态同步）；点击当前排序列头切换升降序，点击其他列切换排序字段。
	/// </summary>
	private void OnColumnHeaderClick(object sender, RoutedEventArgs e) {
		try {
			// 只响应真实数据列头（忽略右侧的 Padding 占位列头）
			if (e.OriginalSource is not GridViewColumnHeader { Role: GridViewColumnHeaderRole.Normal } header
				|| header.Column?.Header is not string headerText) {
				return;
			}
			// 剥掉排序指示箭头（" ↑/↓"后缀）后再查表
			if (!SortableColumnHeaders.TryGetValue(headerText.TrimEnd(' ', '↑', '↓'), out var sortGroup)) {
				return;   // 该列不参与排序
			}
			var viewModel = ViewModel;
			var fileView = viewModel?.FileView;
			if (viewModel == null || fileView == null) {
				return;
			}
			if (fileView.SortByIndex == sortGroup) {
				// 同列：切换升降序
				viewModel.SwitchViewCommand.Execute(fileView.IsAscending ? ViewSortGroup.Descending : ViewSortGroup.Ascending);
			} else {
				// 异列：切换排序字段（保持当前升降序，与资源管理器一致）
				viewModel.SwitchViewCommand.Execute(sortGroup);
			}
		} catch (Exception ex) {
			App.Log("[FileListView] 列头点击排序失败: " + ex.Message);
		}
	}

	/// <summary>
	/// v1.2.19（M1）：刷新详细信息视图列头的排序指示（" ↑ / ↓"后缀）。
	/// 仅作用于支持排序的列；列头重建（切换视图/列变更）与排序变化时调用。
	/// </summary>
	/// <summary>
	/// v1.4.7（PF-007）：按当前 SortBy 给 ListCollectionView.LiveSortingProperties 填"参与排序的项属性名"
	/// （与 FileView.SortByComparer 的比较键一一对应；日期排序的次级键是 Name）。
	/// 不填则 live sorting 无监听属性 → 属性懒加载完成后不会重排。
	/// </summary>
	private static void UpdateLiveSortingProperties(ListCollectionView view, DetailListType sortBy) {
		var props = view.LiveSortingProperties;
		props.Clear();
		switch (sortBy) {
		case DetailListType.Type:
			props.Add(nameof(FileListViewItem.Type));
			break;
		case DetailListType.FileSize:
			props.Add(nameof(FileListViewItem.FileSize));
			break;
		case DetailListType.DateModified:
			props.Add(nameof(FileSystemItem.DateModified));
			props.Add(nameof(FileListViewItem.Name));
			break;
		case DetailListType.DateCreated:
			props.Add(nameof(FileSystemItem.DateCreated));
			props.Add(nameof(FileListViewItem.Name));
			break;
		default:
			props.Add(nameof(FileListViewItem.Name));
			break;
		}
	}

	private void UpdateColumnHeaderSortIndicators() {
		if (View is not GridView gridView || ViewModel?.FileView is not { } fileView) {
			return;
		}
		var current = fileView.SortByIndex;
		var ascending = fileView.IsAscending;
		foreach (var column in gridView.Columns) {
			if (column.Header is not string text) {
				continue;
			}
			var baseText = text.TrimEnd(' ', '↑', '↓');
			if (!SortableColumnHeaders.TryGetValue(baseText, out var sortGroup)) {
				continue;
			}
			var marked = sortGroup == current ? baseText + (ascending ? " ↑" : " ↓") : baseText;
			if (!string.Equals(column.Header as string, marked, StringComparison.Ordinal)) {
				column.Header = marked;
			}
		}
	}

	private void OnFileViewPropertyChanged(object? sender, PropertyChangedEventArgs e) {
		var fileView = FileView;
		switch (e.PropertyName) {
			case nameof(fileView.FileViewType):
				if (fileView.FileViewType == FileViewType.Details) {
					var view = new GridView();
					columnsConverter.Convert(view.Columns, fileView, autoFitNameWidth);
					View = view;
					WatchNameColumn(view.Columns);
					UpdateColumnHeaderSortIndicators();   // v1.2.19（M1）：重建列头后恢复排序指示
					var padding = Padding;
					contentPanel.Margin = new Thickness(padding.Left, 30d + padding.Top, padding.Right, padding.Bottom);
				} else {
					ItemTemplate = listBoxTemplateConverter.Convert();
					View = null;
					UnwatchNameColumn();
					contentPanel.Margin = Padding;
				}
				break;
			case nameof(fileView.PathType):
			case nameof(fileView.DetailLists):
				if (View is GridView gridView) {
					columnsConverter.Convert(gridView.Columns, fileView, autoFitNameWidth);
					WatchNameColumn(gridView.Columns);
					UpdateColumnHeaderSortIndicators();   // v1.2.19（M1）：同上
				} else {
					ItemTemplate = listBoxTemplateConverter.Convert();
				}
				break;
			case nameof(fileView.SortBy):
			case nameof(fileView.IsAscending):
				listCollectionView!.IsLiveSorting = true;
				// v1.4.7（PF-007）：LiveSortingProperties 必须填上参与排序的项属性名——
				// CustomSort 的 setter 会清空 SortDescriptions，LiveSortingProperties 为空时 WPF 没有可监听的属性，
				// 懒加载属性（Type/DateModified/FileSize 等由后台 LoadAttributes 填上）不会触发重排
				//（按"类型"排序时首屏顺序=枚举顺序、后续也不重排）
				UpdateLiveSortingProperties(listCollectionView, fileView.SortBy);
				listCollectionView.CustomSort = new FileView.SortByComparer(fileView.SortBy, fileView.IsAscending);
				UpdateColumnHeaderSortIndicators();   // v1.2.19（M1）：排序变化后刷新列头指示（↑/↓）
				break;
			case nameof(fileView.GroupBy):
				var groups = listCollectionView!.GroupDescriptions!;
				groups.Clear();
				if (fileView.GroupBy.HasValue) {
					// v1.4.7（ARCH Q1 复核结论：两分支并未写反，保持原样）——按 WPF 实现：
					// GroupStyle.Panel 由 **Level-0** ItemsPresenter 用来排列 GroupItem（分组容器）本身；
					// 最底层组内部的分组项由 subgroup presenter 用 ListView.ItemsPanel（= virtualizingWrapPanel）
					// 排列（dotnet/wpf ItemContainerGenerator.PrepareGrouping：Level>0 且 group.IsBottomLevel →
					// groupStyle=null；ItemsPresenter.AttachToOwner：generator.GroupStyle 非空才用 GroupStyle.Panel）。
					// 因此"图标视图+分组"组内项仍走 wrap 布局，不会变成单列竖排
					GroupStyleInstance.Panel = virtualizingStackPanel;
					listCollectionView.IsLiveGrouping = true;
					IValueConverter? converter = null;
					switch (fileView.GroupBy) {
						case DetailListType.DateCreated:
						case DetailListType.DateModified:
							converter = DateTimeGroupingConverter.Instance.Value;
							break;
						case DetailListType.FileSize:
						case DetailListType.TotalSpace:
							converter = FileSizeGroupingConverter.Instance.Value;
							break;
						case DetailListType.Name:
							converter = NameGroupingConverter.Instance.Value;
							break;
					}
					groups.Add(new PropertyGroupDescription(fileView.GroupBy.ToString(), converter));
				} else {
					GroupStyleInstance.Panel = virtualizingWrapPanel;
					listCollectionView.IsLiveGrouping = false;
				}
				break;
			case nameof(fileView.ItemSize):
				OnPropertyChanged(nameof(ItemWidth));
				OnPropertyChanged(nameof(ItemHeight));
				OnPropertyChanged(nameof(ActualItemSize));
				break;
		}
	}

	public override void OnApplyTemplate() {
		base.OnApplyTemplate();
		// 模板子元素取自硬编码的 XAML 模板，正常必然存在；
		// 此处加诊断：若真出现缺失（模板被替换等异常情形）可在日志中定位
		var scrollViewerChild = GetTemplateChild("ViewScrollViewer") as ScrollViewer;
		var contentPanelChild = GetTemplateChild("ContentPanel") as SimplePanel;
		var selectionRectChild = GetTemplateChild("SelectionRect") as Border;
		if (scrollViewerChild == null || contentPanelChild == null || selectionRectChild == null) {
			App.Log("[FileListView] 模板子元素缺失: scrollViewer=" + (scrollViewerChild != null)
				+ " contentPanel=" + (contentPanelChild != null) + " selectionRect=" + (selectionRectChild != null));
		}
		scrollViewer = scrollViewerChild;
		contentPanel = contentPanelChild!;
		selectionRect = selectionRectChild!;
		// v1.2.19（M8）：拖放边缘滚动的渐变提示（纯装饰元素，缺失不视为异常）
		dragScrollHintTop = GetTemplateChild("DragScrollHintTop") as Border;
		dragScrollHintBottom = GetTemplateChild("DragScrollHintBottom") as Border;
	}

	/// <summary>
	/// 从原始事件源元素解析对应的 FileListViewItem（鼠标移动与拖放共用）
	/// </summary>
	private FileListViewItem? GetItemFromElement(object? source) {
		if (source is DependencyObject o) {
			return ContainerFromElement(o) switch {
				ListBoxItem i => (FileListViewItem)i.Content,
				DataGridRow r => (FileListViewItem)r.Item,
				_ => null
			};
		}
		return null;
	}

	/// <summary>
	/// v1.2.25：本次鼠标按下是否落在"正在重命名的编辑框"内。
	/// 事件源可能是文本内容（Run 等内容元素），必须用 FindAncestor（含内容元素父链）回溯，
	/// 不能用视觉树专用的 FindParent。
	/// </summary>
	private bool IsRenameEditorHit(MouseButtonEventArgs e) {
		if (ViewModel?.RenamingItem == null) {
			return false;
		}
		return e.OriginalSource.FindAncestor<FileNameCell>() is { } cell && cell.IsEditorHit(e);
	}

	/// <summary>
	/// 判断点击源是否落在文件列表的可交互区域内（Popup/列表外/Expander 上则返回 false）
	/// </summary>
	private bool IsHitInListArea(object source) {
		if (source.FindParent<Popup>() != null) {  // 如果点在了Popup内
			return false;
		}
		if (source.FindParent<VirtualizingPanel, FileListView>() == null) {  // 如果没有点击在VirtualizingPanel的范围内
			return false;
		}
		if (source.FindParent<Expander, VirtualizingPanel>() != null) {  // 如果点击在了Expander上
			return false;
		}
		return true;
	}

	/// <summary>
	/// 判断点击是否构成双击（位移在拖拽阈值内且间隔在双击时间内）
	/// </summary>
	private bool IsClickWithinDoubleClickTime(Point point) {
		return Math.Abs(point.X - prevMouseUpPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
		       Math.Abs(point.Y - prevMouseUpPoint.Y) < SystemParameters.MinimumVerticalDragDistance &&
		       DateTimeOffset.Now <= prevMouseUpTime.AddMilliseconds(Win32Interop.GetDoubleClickTime());
	}

	/// <summary>
	/// 选择某一项
	/// </summary>
	/// <param name="fileName"></param>
	public void Select(object? fileName) {
		if (fileName == null) {
			return;
		}
		var item = ItemsSource.FirstOrDefault(item => item.Name == (string)fileName);
		if (item != null) {
			ScrollIntoView(item);
			item.IsSelected = true;
		}
	}

	/// <summary>
	/// 是否鼠标点击了，不加这个可能会从外部拖进来依旧是框选状态
	/// </summary>
	private bool isMouseDown;

	private bool isMouseOnFileNameLabel;

	private bool isPreparedForRenaming;
	/// <summary>
	/// 鼠标按下如果在Row上，就是对应的项；如果不在，就是-1。每次鼠标抬起都重置为-1
	/// </summary>
	private int mouseDownItemIndex;
	/// <summary>
	/// <see cref="mouseDownItemIndex"/>重置为-1之前的值，主要用于shift多选
	/// </summary>
	private int prevMouseDownItemIndex;

	private Point mouseDownPoint;

	/// <summary>
	/// 是否正在框选
	/// </summary>
	private bool isRectSelecting;
	/// <summary>
	/// 是否正在拖放
	/// </summary>
	private bool isDragDropping;

	private Point startSelectionPoint;
	private DispatcherTimer? timer;
	/// <summary>
	/// 是否应启动重命名。
	/// volatile：在 UI 线程（OnPreviewMouseUp / OnPreviewMouseDown）与线程池线程
	/// （下面的 Task.Run 延迟回调）之间共享，无内存屏障时后者可能读到过期的缓存值，
	/// 导致"延迟结束后本该启动重命名却判定为已取消"
	/// </summary>
	private volatile bool shouldRename;

	private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) {
		if (e.OldStartingIndex == prevMouseDownItemIndex) {
			prevMouseDownItemIndex = -1;
		}
		if (e.OldStartingIndex == mouseDownItemIndex) {
			mouseDownItemIndex = -1;
		}
	}

	public void InverseSelection() {
		foreach (var item in ItemsSource) {
			item.IsSelected = !item.IsSelected;
		}
		// v1.4.7（PF-002）：反选直接改数据对象 IsSelected；虚拟化下未生成容器的项不会触发
		// SelectionChanged（不会进入 Selector.SelectedItems → VM.SelectedItems 只收到可见项）。
		// 反选后按数据标志重建 VM.SelectedItems 并刷新（状态栏计数 / Copy / Cut / Delete / CopyAsPath 口径一致）
		ViewModel?.ResyncSelectedItemsFromFlags();
	}

	/// <summary>
	/// 按照文件名选中一批文件并滚动到
	/// </summary>
	/// <param name="fileNames">不是完整路径</param>
	public void SelectItems(IEnumerable<string>? fileNames) {
		if (fileNames == null) {
			UnselectAll();
			return;
		}
		// v1.4.7（PF-031）：批量选择合并刷新——
		// ① AddSingleItem 不逐项刷新文件夹 UI（循环结束统一 RefreshFolderUI 一次，原每项 7 次 PropertyChanged）；
		// ② ScrollIntoView 只对最后一项执行（原逐项滚动 = 500 项 500 次滚动请求）。
		FileListViewItem? lastItem = null;
		var any = false;
		foreach (var fileName in fileNames) {
			var newItem = ViewModel.AddSingleItem(fileName, false);
			if (newItem != null) {
				newItem.IsSelected = true;
				lastItem = newItem;
				any = true;
			}
		}
		if (any) {
			if (lastItem != null) {
				ScrollIntoView(lastItem);
			}
			ViewModel.RefreshFolderUI();
		}
	}

	/// <summary>
	/// 用于处理双击事件
	/// </summary>
	private bool isDoubleClicked;

	private bool isCtrlPressedWhenMouseDown;
	private bool isShiftPressedWhenMouseDown;

	private FileListViewItem? prevMouseUpItem;
	private Point prevMouseUpPoint;
	private DateTimeOffset prevMouseUpTime;

	/// <summary>
	/// 认真观察了自带文件管理器的交互方式。
	/// 当鼠标左键或右键按下时，分以下几种情况：
	///   如果当前正在重命名，那就判断点击的位置是不是重命名的TextBox，如果是就不处理，否则就立即应用重命名并退出重命名状态
	/// 
	///   如果点击在了项目上
	///	    如果之前没有选中项，那就立即选中该项（"立即"指不等鼠标键抬起）
	///     如果之前选中了其他项目（单选或者多选），那就立即清除其他项的选择，并选中该项
	///     如果之前有且只有当前项目选中，那么就什么也不做，但是要在鼠标键左键（右键不计时）松开之后开始计时，计时结束前若没有其他操作就开始该项的重命名
	///     如果之前选中了多个项目，且该项也是选择状态，就什么也不做。此时如果松开按键，那就取消选择其他项，只选中当前项
	/// 
	///   没有点击在项目上
	///		如果按下了ctrl键，那就是反选
	///		如果没按下ctrl键，那就清空选择，同时记录坐标，为框选做准备
	/// </summary>
	/// <param name="e"></param>
	protected override void OnPreviewMouseDown(MouseButtonEventArgs e) {
		isDoubleClicked = false;

		// v1.2.25（用户反馈根因修复 2）：点击落在"正在重命名的编辑框"内时，本控件必须整体让路——
		// ① 下方的 Focus() 会把键盘焦点从编辑框抢到列表控件：编辑框随即失焦，被"失焦即提交"关闭
		//    （用户现象："点击需要重命名的文字，重命名框就关闭/闪烁"）；
		// ② 双击判定会把"连续点击编辑框"误判为双击 → 打开文件（重命名态下绝不该发生）；
		// ③ 选中变更/重命名准备（isPreparedForRenaming、isMouseOnFileNameLabel）也不该在编辑框内响应。
		// 注意必须在 IsHitInListArea 之前拦截：该方法对"文本内容"事件源（Run 等内容元素）自身也可能判定失败。
		if (IsRenameEditorHit(e)) {
			return;
		}

		if (!IsHitInListArea(e.OriginalSource)) {
			return;
		}

		Focus();

		if (e.ChangedButton is MouseButton.Left or MouseButton.Right) {
			isMouseDown = true;
			shouldRename = false;
			mouseDownPoint = e.GetPosition(contentPanel);
			// v1.4.7（F-006）：点击目标取当次事件真实源（原用 MouseMove 缓存的 MouseItem：悬停项被外部移除
			// （watcher/F5/内联改名）后缓存项已不在 Items 里 → Items.IndexOf == -1 → Shift 分支 Items[-1] 越界崩溃）；
			// 再用 Items.Contains 校验一次，陈旧条目按"未点中项目"处理
			var item = GetItemFromElement(e.OriginalSource);
			if (item != null && !Items.Contains(item)) {
				item = null;
			}
			var keyboard = Keyboard.PrimaryDevice;
			isCtrlPressedWhenMouseDown = keyboard.IsKeyDown(Key.LeftCtrl) || keyboard.IsKeyDown(Key.RightCtrl);
			isShiftPressedWhenMouseDown = keyboard.IsKeyDown(Key.LeftShift) || keyboard.IsKeyDown(Key.RightShift);
			if (item != null) {
				mouseDownItemIndex = Items.IndexOf(item);
				if (e.ChangedButton == MouseButton.Left) {
				if (item == prevMouseUpItem && IsClickWithinDoubleClickTime(mouseDownPoint)) {
					isDoubleClicked = true;
						if (ViewModel.SelectedItems.Count > 1) {  // 如果双击就取消其他项的选择，只选择当前项
							foreach (var fileItem in ViewModel.SelectedItems.Where(i => i != item).ToList()) {  // B2-02: ToList - IsSelected=false mutates SelectedItems synchronously; lazy enumeration would throw
								fileItem.IsSelected = false;
							}
						}
						RaiseEvent(new ItemClickEventArgs(ItemDoubleClickedEvent, item));
					} else {
						if (isCtrlPressedWhenMouseDown) {
							prevMouseDownItemIndex = mouseDownItemIndex;
							item.IsSelected = !item.IsSelected;
						} else if (isShiftPressedWhenMouseDown) {
							if (prevMouseDownItemIndex == -1) {
								prevMouseDownItemIndex = mouseDownItemIndex;
								item.IsSelected = true;
							} else if (mouseDownItemIndex >= 0 && mouseDownItemIndex != prevMouseDownItemIndex && Items.Count > 0) {
								// v1.4.7（F-006）：索引钳制到 [0, Count-1]——prevMouseDownItemIndex 可能已失效
								// （条目被外部移除/重排后为 -1 或越界），原实现直接 Items[-1] → 未处理异常 → 进程终止
								var startIndex = Math.Clamp(Math.Min(mouseDownItemIndex, prevMouseDownItemIndex), 0, Items.Count - 1);
								var endIndex = Math.Clamp(Math.Max(mouseDownItemIndex, prevMouseDownItemIndex), 0, Items.Count - 1);
								UnselectAll();
								for (var i = startIndex; i <= endIndex; i++) {
									((FileListViewItem)Items[i]).IsSelected = true;
								}
							}
						} else {
							prevMouseDownItemIndex = mouseDownItemIndex;
							var selectedItems = SelectedItems;
							switch (selectedItems.Count) {
								case 0:
									item.IsSelected = true;
									break;
								case 1 when item.IsSelected && isMouseOnFileNameLabel:
									isPreparedForRenaming = true;
									break;
								case 1:
									UnselectAll();
									item.IsSelected = true;
									break;
								default:
									if (!item.IsSelected) {
										UnselectAll();
										item.IsSelected = true;
									}
									break;
							}
						}
					}
				} else {
					prevMouseDownItemIndex = mouseDownItemIndex;
					var selectedItems = SelectedItems;
					if (selectedItems.Count == 0) {
						item.IsSelected = true;
					} else if (!item.IsSelected) {
						UnselectAll();
						item.IsSelected = true;
					}
				}
			} else {
				if (!isCtrlPressedWhenMouseDown && !isShiftPressedWhenMouseDown) {
					UnselectAll();
				}
				mouseDownItemIndex = -1;
				if (Settings.Current[Settings.CommonSettings.DoubleClickGoUpperLevel].AsBoolean() && prevMouseUpItem == null && e.ChangedButton == MouseButton.Left) {
					if (IsClickWithinDoubleClickTime(mouseDownPoint)) {
						ViewModel.GoToUpperLevelAsync();
					}
				}
			}
			var x = Math.Min(Math.Max(mouseDownPoint.X, 0), contentPanel.ActualWidth);
			var y = Math.Min(Math.Max(mouseDownPoint.Y, 0), contentPanel.ActualHeight);
			// 判空：模板元素缺失属异常情形（OnApplyTemplate 已记录诊断日志），
			// 但此时不应因强解引用把"记录一次日志"升级成"崩溃"
			if (scrollViewer != null) {
				startSelectionPoint = new Point(x + scrollViewer.HorizontalOffset, y + scrollViewer.VerticalOffset);
			}
		}
		e.Handled = true;
	}

	/// <summary>
	/// 框选或者拖放时，自动滚动的速度
	/// </summary>
	private Vector scrollSpeed;

	/// <summary>
	/// 鼠标移动时，分为以下几种情况
	///    如果鼠标点击在项目上，那就进行拖放
	///    如果不在项目上，那就进行框选
	/// </summary>
	/// <param name="e"></param>
	protected override void OnPreviewMouseMove(MouseEventArgs e) {
		// 仅在引用失效或指向别的实例时才新建：本方法随鼠标移动高频触发（可到数百次/秒），
		// 每次 new 一个 WeakReference 会持续制造短命对象、加重 GC 压力
		if (hoverViewRef == null || !hoverViewRef.TryGetTarget(out var hovered) || hovered != this) {
			hoverViewRef = new WeakReference<FileListView>(this);
		}
		var mouseItem = GetItemFromElement(e.OriginalSource);
		MouseItem = mouseItem;
		isMouseOnFileNameLabel = mouseItem != null && e.OriginalSource is TextBlock;
		if (!isMouseDown || isDoubleClicked || isDragDropping) {
			return;
		}
		// 只有isMouseDown（即OnPreviewMouseDown触发过）为true，这个才有用
		if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed) {
			var point = e.GetPosition(contentPanel);
			if (Math.Abs(point.X - mouseDownPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
			    Math.Abs(point.Y - mouseDownPoint.Y) >= SystemParameters.MinimumVerticalDragDistance) {
				if (mouseDownItemIndex != -1) {
					var selectedItems = ViewModel.SelectedItems;
					var paths = selectedItems.Select(static item => item.FullPath).ToArray();  // 一次枚举，三处复用
					if (paths.Length == 0) {
						return;  // B2-01: empty selection (e.g. Ctrl+click cleared it) - skip the empty drag
					}
					SetDraggingPaths(paths);
					var data = new DataObject(DataFormats.FileDrop, paths, true);
					var allowedEffects = selectedItems.Any(static item => item is DiskDriveItem) ? DragDropEffects.Link : DragDropEffects.All;
					isDragDropping = true;
					DragFilesPreview.IsInternalDrag = true;
					// try/finally 保护：DoDragDrop 是阻塞式模态循环，OLE 剪贴板被占用、
					// 数据对象异常等都可能抛异常。原先无保护，异常会让下面的复位语句全部跳过 →
					// isDragDropping 永久为 true，而 OnPreviewMouseMove 开头据此提前返回 →
					// 框选与拖放功能永久失效，只能重启程序
					try {
						DragDrop.DoDragDrop(this, data, allowedEffects);
					} finally {
						DragFilesPreview.IsInternalDrag = false;
						SetDraggingPaths(null);
						isDragDropping = false;
						DragFilesPreview.HidePreview();
						// v1.4.7 返工（.NET 9 兜底）：补丁不可用时内部拖放结束（落下/Esc 取消）后没有 OLE DragLeave 清理 ——
						// 在此同步清掉窗口级拖放数据，避免下次拖入因 Drag 残留被误判"仍在窗口内"（内部拖放的
						// HandleDragLeave 在 IsInternalDrag=true 期间会早退，故必须等上面复位后再清）
						if (!DataObjectContent.DragDropPatchAvailable && DataObjectContent.Drag != null) {
							DataObjectContent.HandleDragLeave();
						}
					}
				} else {
					if (!isRectSelecting) {
						UnselectAll();
						selectionRect.Visibility = Visibility.Visible;
						Mouse.Capture(this);
						scrollSpeed = new Vector();
						timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Input, RectSelectScroll, Dispatcher);
						timer.Start();
						isRectSelecting = true;
					}
					UpdateRectSelection();

					if (point.X < 0) {
						scrollSpeed.X = point.X / 5d;
					} else if (point.X > ActualWidth) {  // 原误用 point.Y：右边界横向滚动失效
						scrollSpeed.X = (point.X - ActualWidth) / 5d;
					} else {
						scrollSpeed.X = 0;
					}

					if (point.Y < 0) {
						scrollSpeed.Y = point.Y / 5d;
					} else if (point.Y > ActualHeight) {
						scrollSpeed.Y = (point.Y - ActualHeight) / 5d;
					} else {
						scrollSpeed.Y = 0;
					}

					e.Handled = true;
				}
			}
		}
	}

	private Rect prevSelectRect;

	/// <summary>
	/// 计算框选的元素
	/// </summary>
	private void UpdateRectSelection() {
		var point = Mouse.GetPosition(contentPanel);
		var actualWidth = contentPanel.ActualWidth;
		var x = Math.Min(Math.Max(point.X, 0), actualWidth) + scrollViewer!.HorizontalOffset;
		var y = Math.Min(Math.Max(point.Y, 0), contentPanel.ActualHeight) + scrollViewer.VerticalOffset;
		double l, t, w, h;
		if (x < startSelectionPoint.X) {
			l = x;
			w = startSelectionPoint.X - x;
		} else {
			l = startSelectionPoint.X;
			w = x - startSelectionPoint.X;
		}
		if (y < startSelectionPoint.Y) {
			t = y;
			h = startSelectionPoint.Y - y;
		} else {
			t = startSelectionPoint.Y;
			h = y - startSelectionPoint.Y;
		}
		var margin = new Thickness(l - scrollViewer.HorizontalOffset, t - scrollViewer.VerticalOffset, 0, 0);
		selectionRect.Margin = margin;
		selectionRect.Width = w;
		selectionRect.Height = h;

		var selectRect = new Rect(margin.Left, margin.Top, w, h);
		var itemHeight = ItemHeight;  // 缓存依赖属性，避免循环内重复读取
		var itemCount = ItemsSource.Count;  // 不变量提出循环外
		var origin = new Point(0, 0);  // 复用原点，消除循环内重复对象创建
		// 虚拟化列表：ContainerFromIndex 对未生成容器返回 null，实际命中项为 O(可见项)。
		// 但列表项总数可能上万，逐项调用仍有可观开销（本方法在框选期间每帧执行）——
		// 因此在"已进入可见区"之后，若连续大量索引都未生成容器，判定已越过可见区末尾并提前结束。
		// 阈值取 500：远大于一屏项数，即使分组视图下组间有间隙也不会误判漏选
		const int missStreakLimit = 500;
		// v1.4.7（PF-028）：不再从索引 0 全扫——先用"上一帧首个已生成容器的索引"探测当前 realized 起点
		// （容器按索引连续生成：探测命中后向前回溯到真正起点；探测不到则小窗口前探，仍找不到再回退 0）；
		// 这样每帧只扫描可见区间（O(可见项)），大目录滚动后框选不再卡顿。
		var scanStart = 0;
		if (rectSelectRealizedStart > 0 && rectSelectRealizedStart < itemCount) {
			var probe = rectSelectRealizedStart;
			var probeLimit = Math.Min(itemCount - 1, rectSelectRealizedStart + 256);
			var found = false;
			while (true) {
				if (ItemContainerGenerator.ContainerFromIndex(probe) is FrameworkElement) {
					found = true;
					break;
				}
				if (probe >= probeLimit) {
					break;
				}
				probe++;
			}
			if (found) {
				// 向前回溯到连续已生成区间的真正起点（向上滚动时缓存起点可能偏后）
				while (probe > 0 && ItemContainerGenerator.ContainerFromIndex(probe - 1) != null) {
					probe--;
				}
				scanStart = probe;
			}
		}
		var sawContainer = false;
		var missStreak = 0;
		for (var i = scanStart; i < itemCount; i++) {
			if (ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement element) {
				if (!sawContainer) {
					rectSelectRealizedStart = i;  // 记录本帧起点供下一帧探测
				}
				sawContainer = true;
				missStreak = 0;
				var topLeft = element.TranslatePoint(origin, contentPanel);
				var itemBounds = new Rect(topLeft.X, topLeft.Y, element.DesiredSize.Width, itemHeight);
				var dataContext = (FileListViewItem)element.DataContext;
				if (itemBounds.IntersectsWith(selectRect)) {
					dataContext.IsSelected = true;
				} else if (itemBounds.IntersectsWith(prevSelectRect)) {
					dataContext.IsSelected = false;
				}
			} else if (sawContainer && ++missStreak > missStreakLimit) {
				break;  // 已越过可见区：后续索引均无容器，无需继续扫描
			}
		}
		prevSelectRect = selectRect;
	}

	/// <summary>
	/// v1.4.7（PF-028）：框选扫描的 realized 起点缓存（-1 = 尚无估计，从 0 开始）。
	/// 每帧以它为起点探测，避免虚拟化列表下从索引 0 全扫到可见区。
	/// </summary>
	private int rectSelectRealizedStart = -1;

	protected override void OnPreviewMouseUp(MouseButtonEventArgs e) {
		// v1.2.9 B2-03：兜底复位——OLE 拖放期间鼠标被系统捕获，本控件能收到鼠标抬起事件
		// 说明当前没有任何拖放在进行；若 isDragDropping 仍为 true（Esc/拖到别处结束等路径漏复位），
		// 在此统一清掉，避免 ScrollIntoView 被永久禁用
		isDragDropping = false;
		if (isMouseDown && !isDoubleClicked && e.ChangedButton is MouseButton.Left or MouseButton.Right) {
			isMouseDown = false;
			if (isRectSelecting) {  // 如果正在框选，那就取消框选
				isRectSelecting = false;
				selectionRect.Visibility = Visibility.Collapsed;
				Mouse.Capture(null);
				timer?.Stop();
			} else if (IsHitInListArea(e.OriginalSource)) {
				var isClickOnItem = mouseDownItemIndex >= 0 && mouseDownItemIndex < ItemsSource.Count;
				if (isClickOnItem) {
					prevMouseUpItem = (FileListViewItem)Items[mouseDownItemIndex];
				} else {
					prevMouseUpItem = null;
				}
				if (isPreparedForRenaming) {
					isPreparedForRenaming = false;
					if (mouseDownItemIndex >= 0 && mouseDownItemIndex < ItemsSource.Count && DateTimeOffset.Now > prevMouseUpTime.AddMilliseconds(Win32Interop.GetDoubleClickTime() * 1.5)) {
						var item = (FileListViewItem)Items[mouseDownItemIndex];
						if (!shouldRename) {
							shouldRename = true;
							Task.Run(async () => {
								try {
									await Task.Delay(Win32Interop.GetDoubleClickTime());
									if (shouldRename) {
										await Dispatcher.BeginInvoke(() => ViewModel.StartRename(item));
									}
								} catch (Exception) {
									// 重命名启动失败（文件被删/权限）：静默忽略，避免后台线程未观察异常
								} finally {
									shouldRename = false;
								}
							});
						} else {
							shouldRename = false;
						}
					}
				} else {
					switch (e.ChangedButton) {
						case MouseButton.Left when isClickOnItem:
							if (!isCtrlPressedWhenMouseDown && !isShiftPressedWhenMouseDown) {
								foreach (var selectedItem in ViewModel.SelectedItems.Where(selectedItem => selectedItem != prevMouseUpItem).ToList()) {
									selectedItem.IsSelected = false;
								}
							}
							break;
						case MouseButton.Right when isClickOnItem: {
							ShowItemContextMenu((FileListViewItem)Items[mouseDownItemIndex]);
							break;
						}
						case MouseButton.Right:
							UnselectAll();
							if (IsFullContextMenuMode()) {
								// 完整菜单模式：空白处右键直接显示当前文件夹的系统菜单
								ShowFullContextMenu(null);
							} else {
								openedContextMenu = ContextMenu!;
								openedContextMenu.IsOpen = true;
							}
							break;
					}
				}
				prevMouseUpTime = DateTimeOffset.Now;
				prevMouseUpPoint = e.GetPosition(contentPanel);

				e.Handled = true;
			}
		}
		mouseDownItemIndex = -1;
	}

	private void ShowItemContextMenu(FileListViewItem item) {
		// 右键菜单样式为"完整菜单"时，直接弹出系统菜单的全部项目
		if (IsFullContextMenuMode()) {
			ShowFullContextMenu(item);
			return;
		}
		openedContextMenu = fileListViewItemContextMenuConverter.Convert(item);
		openedContextMenu.SetValue(FileItemAttach.FileItemProperty, item);
		openedContextMenu.DataContext = this;
		var ext = Path.GetExtension(item.FullPath);
		FileAssocList.Clear();
		if (!string.IsNullOrWhiteSpace(ext) && ViewModel.SelectedItems.Count == 1) {
			var menu = openedContextMenu;
			// 后台线程获取"打开方式"列表：SHAssocEnumHandlers 首次枚举关联程序是同步 Shell 调用，
			// 放后台避免右键菜单弹出卡顿；GetAssocList 内部有缓存，后续命中无感
			_ = Task.Run(() => FileAssocItem.GetAssocList(ext))
				.ContinueWith(t => {
					// v1.3.7（P2 修复）：任务失败时原先整段静默跳过 —— 右键菜单的"打开方式"
					// 子项空着、无提示、无日志，异常只在 GC 时才进 UnobservedTaskException
					if (t.IsFaulted) {
						App.Log("[Assoc] 获取打开方式列表失败: " + ext + " | "
							+ (t.Exception?.GetBaseException().Message ?? "未知"));
						return;
					}
					// 竞态守卫：回调期间若已右键了其他文件（openedContextMenu 已更换），丢弃本次结果，
					// 避免慢任务后完成覆盖新文件的"打开方式"列表
					if (t.IsCompletedSuccessfully && ReferenceEquals(openedContextMenu, menu)) {
						foreach (var fileAssocItem in t.Result) {
							FileAssocList.Add(fileAssocItem);
						}
					}
				}, TaskScheduler.FromCurrentSynchronizationContext());
		}
		openedContextMenu.IsOpen = true;
	}

	/// <summary>
	/// 右键菜单样式是否为"完整菜单"（设置 → 自定义，默认完整菜单）
	/// </summary>
	private static bool IsFullContextMenuMode() {
		return Settings.Current[Settings.CommonSettings.ContextMenuStyle].AsInt32(0) == 0;
	}

	/// <summary>
	/// 直接显示系统完整右键菜单（与系统文件管理器一致，无需再点"显示更多选项"）
	/// </summary>
	private void ShowFullContextMenu(FileListViewItem? clickedItem) {
		ContextMenu? shellMenu = null;
		try {
			List<FileListViewItem> targets;
			if (clickedItem == null) {
				targets = ViewModel.SelectedItems.ToList();  // 空白处右键：对选中项操作（通常为空）
			} else if (ViewModel.SelectedItems.Contains(clickedItem)) {
				targets = ViewModel.SelectedItems.ToList();  // 右键的项在选中集内：作用于全部选中项
			} else {
				// 右键未选中的项：先选中它（与系统文件管理器行为一致）。
				// 必须选中——依赖"当前选中项"的命令（如重命名、剪切）否则会因选中集为空而无效
				UnselectAll();
				clickedItem.IsSelected = true;
				targets = new List<FileListViewItem> { clickedItem };
			}

			if (targets.Count == 0) {
				// 空白处：显示文件夹"背景"菜单（查看/排序/刷新/粘贴/新建等，与系统资源管理器一致）。
				// 不能调用 ShowShellContextMenu——那是"项目菜单"（把文件夹当被右键的项目，
				// 弹出 打开/编辑/发送到 等），语义完全不同
				var folder = ViewModel.Folder;
				if (folder is ISpecialFolder specialFolder) {
					Shell32Interop.ShowShellBackgroundContextMenu(specialFolder.Csidl);
				} else if (!string.IsNullOrEmpty(folder.FullPath)) {
					// v1.2.28（用户反馈修复）：改走"构建 → 补入宿主项 → 显示"，修复菜单显示不完整
					ShowFullBackgroundContextMenu(folder.FullPath);
				}
				return;
			}
			if (targets[0] is ISpecialFolder) {
				// 特殊文件夹（如此电脑）：系统菜单已含其全部操作，无需补充
				Shell32Interop.ShowShellContextMenu(targets.Select(static i => ((ISpecialFolder)i).Csidl).ToArray());
				return;
			}

			var menu = Shell32Interop.BuildShellContextMenu(targets.Select(static i => i.FullPath).ToArray());
			if (menu == null) {
				ShowCompactContextMenu(clickedItem, "系统菜单为空");
				return;
			}
			shellMenu = menu;
			menu.DataContext = this;
			AddRenameToShellMenu(menu, targets);
			menu.IsOpen = true;
			shellMenu = null;   // 已成功显示：原生资源释放由菜单 Closed 事件负责
		} catch (Exception e) {
			// v1.4.7（F-011）：菜单已构建成功但显示前/显示时异常 → 菜单从未打开，Closed 永不触发；
			// 必须主动兜底释放原生资源（HMENU + IContextMenu），否则永久泄漏
			if (shellMenu != null) {
				Shell32Interop.DisposeShellMenuResources(shellMenu);
			}
			// 系统菜单构建失败时退回简洁菜单，保证右键始终可用
			ShowCompactContextMenu(clickedItem, e.Message);
		}
	}

	/// <summary>
	/// v1.2.28（用户反馈：空白处右键菜单显示不完整）：构建 shell 背景菜单后补入宿主专属项再显示。
	///
	/// 根因：Shell 的"文件夹背景菜单"（CreateViewObject + QueryContextMenu(CMF_Explore)）只提供
	/// shell 自身能给的项——新建、属性，以及第三方 shell 扩展（Git/WinMerge/搜索工具等）。
	/// 而"查看 / 排序方式 / 刷新"在系统文件管理器里是**宿主程序自己加**的（属于宿主 UI），
	/// shell 不会提供。原实现直接把 shell 菜单显示出来，所以看起来"少了这几项"。
	///
	/// 修复：构建出 WPF ContextMenu（含 shell 项）后，在顶部插入 查看 / 排序方式 / 刷新 + 分隔符，再显示。
	/// 菜单每次右键都重新构建，故选中状态在插入时按当前 FileView 直接赋值即可。
	/// </summary>
	private void ShowFullBackgroundContextMenu(string folderPath) {
		var menu = Shell32Interop.BuildShellBackgroundContextMenu(
			folderPath,
			// v1.4.3（用户反馈修复）：shell 背景菜单的"新建 → 文件夹"改走程序内建创建逻辑
			//（CreateCommand → 新建完成后自动进入内联重命名，与系统资源管理器行为一致）。
			// 原 InvokeCommand 由 shell 直接创建文件夹，宿主无从得知创建完成时机，无法触发重命名
			() => ViewModel.CreateCommand.Execute(CreateFolderItem.Singleton));
		if (menu == null) {
			// 构建失败：退回原生显示，至少保证右键可用（同样挂接"新建文件夹"拦截）
			Shell32Interop.ShowShellBackgroundContextMenu(
				folderPath,
				() => ViewModel.CreateCommand.Execute(CreateFolderItem.Singleton));
			return;
		}
		try {
			menu.DataContext = this;
			InsertBackgroundHostItems(menu);
			menu.IsOpen = true;
		} catch {
			// v1.4.7（F-011）：菜单已构建但从未打开（Closed 不会触发）→ 兜底释放原生资源后再抛出，
			// 由 ShowFullContextMenu 的 catch 回退简洁菜单
			Shell32Interop.DisposeShellMenuResources(menu);
			throw;
		}
	}

	/// <summary>v1.2.28：向 shell 背景菜单顶部插入宿主专属项（查看 / 排序方式 / 刷新）</summary>
	private void InsertBackgroundHostItems(ContextMenu menu) {
		var hostItems = new List<object> {
			BuildViewMenuItem(),
			BuildSortMenuItem(),
			BuildGroupByMenuItem(),
			new MenuItem {
				// v1.2.29：文案带 Alt 访问键，与系统资源管理器菜单观感一致
				Header = WithAccessKey("Refresh", "E"),
				Icon = TryFindResource("RefreshDrawingImage"),
				Command = new SimpleCommand(_ => ViewModel.Refresh())
			},
			new Separator()
		};
		// v1.2.29（用户反馈）：补"粘贴"—— 与资源管理器一致，仅在剪贴板中有可粘贴内容时出现。
		// 注意：是否可粘贴由 ViewModel.CanPaste 决定（含只读目录判断），此处与工具栏按钮同源。
		if (ViewModel.CanPaste) {
			hostItems.Add(new MenuItem {
				Header = WithAccessKey("Paste", "P"),
				Icon = TryFindResource("PasteDrawingImage"),
				Command = ViewModel.FileItemCommand,
				CommandParameter = "Paste"
			});
			hostItems.Add(new Separator());
		}
		for (var i = hostItems.Count - 1; i >= 0; i--) {
			menu.Items.Insert(0, hostItems[i]);
		}
	}

	/// <summary>
	/// v1.2.29：与资源管理器一致的 Alt 访问键文案（如 "查看(_V)"）。
	/// WPF 中下划线后的字符即访问键（按住 Alt 直接触发），单下划线是**有意**写法。
	/// </summary>
	private static string WithAccessKey(string textKey, string key) => textKey.L() + "(_" + key + ")";

	/// <summary>v1.2.29："分组依据"子菜单（补全与资源管理器的差异项）</summary>
	private MenuItem BuildGroupByMenuItem() {
		var group = new MenuItem { Header = WithAccessKey("GroupBy", "P") };
		var current = FileView.GroupByIndex;
		void Add(string headerKey, ViewSortGroup value) {
			group.Items.Add(new MenuItem {
				Header = headerKey.L(),
				Command = ViewModel.SwitchViewCommand,
				CommandParameter = value,
				IsChecked = current == value
			});
		}
		Add("None", ViewSortGroup.GroupByNone);
		Add("Name", ViewSortGroup.GroupByName);
		Add("DateModified", ViewSortGroup.GroupByDateModified);
		Add("Type", ViewSortGroup.GroupByType);
		Add("FileSize", ViewSortGroup.GroupByFileSize);
		return group;
	}

	/// <summary>v1.2.28："查看"子菜单（图标与选中标记与工具栏/简洁菜单保持一致）</summary>
	private MenuItem BuildViewMenuItem() {		var view = new MenuItem { Header = WithAccessKey("View", "V") };
		var current = FileView.FileViewTypeIndex;
		void Add(string headerKey, ViewSortGroup group, string iconKey) {
			view.Items.Add(new MenuItem {
				Header = headerKey.L(),
				Icon = TryFindResource(iconKey),
				Command = ViewModel.SwitchViewCommand,
				CommandParameter = group,
				IsChecked = current == group
			});
		}
		Add("LargeIcons", ViewSortGroup.LargeIcons, "LargeIconsDrawingImage");
		Add("MediumIcons", ViewSortGroup.MediumIcons, "MediumIconsDrawingImage");
		Add("SmallIcons", ViewSortGroup.SmallIcons, "SmallIconsDrawingImage");
		Add("List", ViewSortGroup.List, "ListDrawingImage");
		Add("Details", ViewSortGroup.Details, "DetailsDrawingImage");
		Add("Tiles", ViewSortGroup.Tiles, "TilesDrawingImage");
		Add("Content", ViewSortGroup.Content, "ContentDrawingImage");
		return view;
	}

	/// <summary>v1.2.28："排序方式"子菜单（含升序/降序，状态与简洁菜单一致）</summary>
	private MenuItem BuildSortMenuItem() {
		var sort = new MenuItem { Header = WithAccessKey("Sort", "O") };
		var current = FileView.SortByIndex;
		void Add(string headerKey, ViewSortGroup group) {
			sort.Items.Add(new MenuItem {
				Header = headerKey.L(),
				Command = ViewModel.SwitchViewCommand,
				CommandParameter = group,
				IsChecked = current == group
			});
		}
		Add("Name", ViewSortGroup.SortByName);
		Add("DateModified", ViewSortGroup.SortByDateModified);
		Add("Type", ViewSortGroup.SortByType);
		Add("FileSize", ViewSortGroup.SortByFileSize);
		sort.Items.Add(new Separator());
		var ascending = FileView.IsAscending;
		sort.Items.Add(new MenuItem {
			Header = "Ascending".L(),
			Icon = TryFindResource("SortAscendingDrawingImage"),
			Command = ViewModel.SwitchViewCommand,
			CommandParameter = ViewSortGroup.Ascending,
			IsChecked = ascending
		});
		sort.Items.Add(new MenuItem {
			Header = "Descending".L(),
			Icon = TryFindResource("SortDescendingDrawingImage"),
			Command = ViewModel.SwitchViewCommand,
			CommandParameter = ViewSortGroup.Descending,
			IsChecked = !ascending
		});
		return sort;
	}

	/// <summary>
	/// 确保完整菜单中有"重命名"项。
	/// 处理策略：
	///   1. 若 shell 已提供（查询菜单时传入 CMF.CanRename，系统会自行加入"重命名"项），
	///      则把该项的命令改写为程序内部的重命名逻辑——系统菜单的"重命名"依赖资源管理器
	///      （IShellView 宿主）才能工作，本程序没有该宿主，直接调用会无响应；
	///   2. 若 shell 未提供，则在菜单最上方补入一项。
	/// </summary>
	private void AddRenameToShellMenu(ContextMenu menu, List<FileListViewItem> targets) {
		if (targets.Count == 0 || !targets.All(static i => i is FileSystemItem) || ViewModel.Folder.IsReadonly) {
			return;  // 非文件系统项（特殊文件夹）或只读目录不支持重命名
		}
		var renameText = "Rename".L();
		foreach (var obj in menu.Items) {
			if (obj is MenuItem { Header: string header } existing && string.Equals(header, renameText, StringComparison.OrdinalIgnoreCase)) {
				// 命中系统提供的"重命名"：保留其外观（位置/图标/文字），仅替换为内部命令
				existing.Command = ViewModel.FileItemCommand;
				existing.CommandParameter = "Rename";
				return;
			}
		}
		// 系统未提供 → 手动补入
		var renameItem = new MenuItem {
			Header = renameText,
			Icon = TryFindResource("RenameDrawingImage"),
			Command = ViewModel.FileItemCommand,
			CommandParameter = "Rename"
		};
		var separator = new Separator();
		if (TryFindResource("SeparatorBaseStyle") is Style separatorStyle) {
			separator.Style = separatorStyle;
		}
		menu.Items.Insert(0, separator);
		menu.Items.Insert(0, renameItem);
	}

	/// <summary>
	/// 退回简洁右键菜单（完整菜单不可用时保证右键功能可用）
	/// </summary>
	private void ShowCompactContextMenu(FileListViewItem? item, string reason) {
		App.Log("[ContextMenu] 退回简洁菜单：" + reason);
		if (item == null) {
			openedContextMenu = ContextMenu!;
		} else {
			openedContextMenu = fileListViewItemContextMenuConverter.Convert(item);
			openedContextMenu.SetValue(FileItemAttach.FileItemProperty, item);
		}
		openedContextMenu.DataContext = this;
		openedContextMenu.IsOpen = true;
	}

	protected override void OnSelectionChanged(SelectionChangedEventArgs e) {
		base.OnSelectionChanged(e);

		if (isDataContextChanging) {
			isDataContextChanging = false;
			return;
		}

		ViewModel.ChangeSelection(e);
	}

	protected override void OnPreviewMouseWheel(MouseWheelEventArgs e) {
		if (previewPopup is { IsOpen: true }) {
			previewPopup.HandleMouseScroll(e);
			e.Handled = true;
			return;
		}
		// v1.2.0：Ctrl+滚轮缩放视图（对应 TODO"图标太小时需要调整显示模式"）
		// 在图标类视图间按档位缩放：超大→大→中→小→列表；缩到最小时自动切列表
		if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
		    ViewModel.ZoomView(e.Delta > 0)) {
			e.Handled = true;
			return;
		}
		base.OnPreviewMouseWheel(e);
	}

	/// <summary>
	/// 屏蔽原有的AutoScroll
	/// </summary>
	/// <param name="e"></param>
	protected override void OnIsMouseCapturedChanged(DependencyPropertyChangedEventArgs e) { }

	/// <summary>
	/// 最后悬停的 FileListView（鼠标最近一次移动所在的实例），弱引用防止实例被静态持有泄漏
	/// </summary>
	private static WeakReference<FileListView>? hoverViewRef;
	private static PreviewPopup? previewPopup;

	/// <summary>
	/// 悬停预览回调（静态：不捕获实例，多标签各自订阅互不影响；读 hoverViewRef 指向的最后悬停实例）
	/// </summary>
	private static void MouseHoverTimerWork() {
		// 注意：hoverViewRef 在鼠标从未悬停过时就是 null（! 运算符只抑制编译警告，不改变运行时行为），
		// 此处必须显式判空，否则会抛 NullReferenceException 并从定时器回调逃逸导致进程崩溃
		if (hoverViewRef == null || !hoverViewRef.TryGetTarget(out var view)) {
			if (previewPopup is { IsOpen: true }) {
				previewPopup.Close();
				previewPopup = null;
			}
			return;
		}
		var item = view.MouseItem;
		// 如果鼠标处没有项目或者没有按下Space（Space 为 Alt 悬停预览的触发键）
		if (item == null || Keyboard.IsKeyUp(Key.Space)) {
			if (previewPopup is { IsOpen: true }) {  // 如果popup是打开状态，那就关闭
				previewPopup.Close();
				previewPopup = null;
			}
		} else if (view.OwnerWindow.IsActive && (previewPopup == null || previewPopup.FilePath != item.FullPath)) {  // 有项目且按下了Space，打开预览
			var newPopup = PreviewPopup.ChoosePopup(item.FullPath);
			if (previewPopup is { IsOpen: true } && newPopup != previewPopup) {
				previewPopup.Close();
				previewPopup = null;
			}
			if (newPopup != null) {
				previewPopup = newPopup;
				previewPopup.Placement = PlacementMode.Mouse;
				previewPopup.HorizontalOffset = 20d;
				previewPopup.VerticalOffset = 20d;
				previewPopup.Load(item.FullPath);
			}
		}
	}

	public void ScrollIntoView(FileListViewItem? item) {
		if (!isRectSelecting && !isDragDropping) {
			if (scrollViewer == null) {
				return;  // 模板元素缺失（OnApplyTemplate 已记录日志）：跳过滚动，不影响其它功能
			}
			if (item == null) {
				scrollViewer.ScrollToTop();
			} else {
				ScrollIntoView((object)item);
			}
		}
	}

	/// <summary>
	/// 根据一个字符串来快速选中一项（前缀优先，其次包含；忽略大小写，无字符串分配）。
	/// 原实现按"前缀/包含 × 前后两段"拆成 4 次独立遍历，最坏要扫 2 遍全表；
	/// 现改为单次环绕遍历——同时判断前缀匹配（命中即选中返回）并记住首个包含匹配作为兜底，
	/// 语义与原先完全等价（同样是"从当前选中项之后开始、环绕一圈、前缀优先"），
	/// 但最多只扫一遍
	/// </summary>
	/// <param name="s"></param>
	public void SelectByText(string s) {
		var count = Items.Count;
		if (count == 0 || string.IsNullOrEmpty(s)) {
			return;
		}
		// 多选状态下从列表开头找（与系统资源管理器一致），否则从当前项之后开始
		var startIndex = SelectedItems.Count > 1 ? 0 : SelectedIndex + 1;
		if (startIndex < 0 || startIndex >= count) {
			startIndex = 0;
		}
		FileListViewItem? containsCandidate = null;
		for (var offset = 0; offset < count; offset++) {
			var index = startIndex + offset;
			if (index >= count) {
				index -= count;  // 环绕
			}
			if (Items[index] is not FileListViewItem item) {
				continue;
			}
			var text = item.DisplayText;
			if (text.StartsWith(s, StringComparison.OrdinalIgnoreCase)) {
				SelectSingle(item);
				return;  // 前缀匹配优先：命中即结束
			}
			if (containsCandidate == null && text.Contains(s, StringComparison.OrdinalIgnoreCase)) {
				containsCandidate = item;  // 记录首个包含匹配，遍历结束仍无前缀匹配时使用
			}
		}
		if (containsCandidate != null) {
			SelectSingle(containsCandidate);
		}
	}

	/// <summary>
	/// 选中单项并滚动到可见位置（键盘快速定位复用）
	/// </summary>
	private void SelectSingle(FileListViewItem item) {
		UnselectAll();
		ScrollIntoView(item);
		item.IsSelected = true;
	}

	private void RectSelectScroll(object? sender, EventArgs e) {
		scrollViewer!.ScrollToHorizontalOffset(scrollViewer.HorizontalOffset + scrollSpeed.X);
		scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset + scrollSpeed.Y);
		UpdateRectSelection();
	}

	protected override void OnDragEnter(DragEventArgs e) {
		StopDragScroll();  // v1.2.0：新一轮拖放开始，清理上一轮可能残留的自动滚动
		isDragDropping = true;
		var data = DataObjectContent.Drag;
		if (data is { Type: DataObjectType.FileDrop }) {  // TODO: 更多格式
			SetDraggingPaths(data.Data as string[]);
		} else {
			SetDraggingPaths(null);
		}
		e.Handled = true;
	}

	protected override void OnDragLeave(DragEventArgs e) {
		var mousePos = e.GetPosition(this);
		if (mousePos.X > 0 && mousePos.Y > 0 && mousePos.X < ActualWidth && mousePos.Y < ActualHeight) {
			// v1.2.9 B2-03：鼠标仍在界内的 DragLeave 多是 WPF 在子元素间切换产生的"假离境"
			// （不能直接复位）。但 Esc 取消拖放 / 拖到其它控件释放时，OLE 会以最后坐标调用
			// OleDragLeave（DataObjectContent 的 Harmony 补丁在此期间置 IsWindowDragLeave）——
			// 此时是真实拖放结束，必须复位，否则 isDragDropping 永久为 true → ScrollIntoView 被静默禁用
			if (DataObjectContent.IsWindowDragLeave) {
				StopDragScroll();
				isDragDropping = false;
			} else if (!DataObjectContent.DragDropPatchAvailable && !dragLeaveEndCheckPending) {
				// v1.4.7 返工（.NET 9 兜底）：补丁不可用时无法同步区分真假离境 —— 延迟一拍确认：
				// 若窗口级拖放数据已被清理（真正结束：Esc 取消/拖到别处释放），复位本列表的拖放会话
				dragLeaveEndCheckPending = true;
				Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
					dragLeaveEndCheckPending = false;
					if (!DataObjectContent.DragDropPatchAvailable && DataObjectContent.Drag == null) {
						StopDragScroll();
						isDragDropping = false;
					}
				}));
			}
			return;
		}
		StopDragScroll();  // v1.2.0：拖出列表，停止自动滚动
		isDragDropping = false;
		DragFilesPreview.Singleton.Destination = null;
		if (prevDragOnItem != null) {
			prevDragOnItem.IsSelected = false;
			prevDragOnItem = null;
		}
	}

	/// <summary>
	/// 上一个拖放到的item
	/// </summary>
	private FileListViewItem? prevDragOnItem;

	/// <summary>v1.4.7 返工（.NET 9 兜底）：已排入一次"真假离境"确认（见 OnDragLeave），避免高频重复排入</summary>
	private bool dragLeaveEndCheckPending;

	/// <summary>
	/// 拖放边缘自动滚动（v1.2.0，对应 TODO"文件拖放需要添加滚动提示"）。
	/// 拖动时鼠标靠近列表上/下边缘（<see cref="DragScrollEdgeSize"/> 像素内）即持续滚动，
	/// 使文件可以拖放到当前视野之外的目标（如长列表下方/上方的文件夹）。
	/// 速度随距边缘的接近程度线性加速（越近越快），与 Windows 资源管理器行为一致。
	/// </summary>
	private DispatcherTimer? dragScrollTimer;

	/// <summary>触发自动滚动的边缘宽度（像素）</summary>
	private const double DragScrollEdgeSize = 50d;

	/// <summary>每帧最大滚动像素数（定时器间隔 50ms，约 20 帧/秒）</summary>
	private const double DragScrollMaxStep = 24d;

	/// <summary>当前帧的滚动方向与速度（0=不滚动；正=向下，负=向上）</summary>
	private double dragScrollVelocity;

	private void UpdateDragScroll(Point mousePos) {
		if (scrollViewer == null) {
			return;
		}
		var height = ActualHeight;
		double velocity = 0;
		if (mousePos.Y < DragScrollEdgeSize) {
			// 上边缘：越接近顶部越快（负方向）
			var ratio = 1d - Math.Max(0d, mousePos.Y) / DragScrollEdgeSize;
			velocity = -DragScrollMaxStep * ratio;
		} else if (mousePos.Y > height - DragScrollEdgeSize) {
			// 下边缘：越接近底部越快（正方向）
			var ratio = 1d - Math.Max(0d, height - mousePos.Y) / DragScrollEdgeSize;
			velocity = DragScrollMaxStep * ratio;
		}
		dragScrollVelocity = velocity;
		// v1.2.19（M4）：心跳时间戳——拖放会话期间每次 DragOver 都会刷新，会话结束后停止刷新
		lastDragOverTick = Environment.TickCount64;
		// v1.2.19（M8）：同步边缘渐变提示（开始/停止滚动、方向切换）
		SetDragScrollHint(velocity < 0, velocity > 0);
		if (velocity == 0) {
			return;
		}
		// v1.2.1 修复：内部拖放时【立即】执行一次滚动（不依赖 DispatcherTimer）。
		// 原因：同窗口内部拖放走 DragDrop.DoDragDrop 的 OLE 模态循环——它阻塞本线程的
		// DispatcherTimer 回调（Timer 在拖放期间完全不触发，"移到边缘自动滚动"对内部拖放失效）；
		// 而 OnDragOver 由 OLE 在模态循环内持续回调，在此直接滚动即可覆盖内部拖放的移动场景。
		// 外部拖入不做即时滚动（外部拖入时本窗口 Dispatcher 正常，Timer 已在持续滚动），
		// 避免两套机制叠加导致速度翻倍。
		if (DragFilesPreview.IsInternalDrag) {
			ScrollByPixels(velocity);
		}
		StartDragScroll();
	}

	private void StartDragScroll() {
		if (dragScrollTimer != null) {
			return;  // 已在滚动
		}
		dragScrollTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
		dragScrollTimer.Tick += DragScrollTimer_OnTick;
		dragScrollTimer.Start();
	}

	private void DragScrollTimer_OnTick(object? sender, EventArgs e) {
		// v1.2.19（M4）：心跳守卫——拖放会话异常结束（Esc 取消 / 拖到别处释放等未知路径）时
		// OnDragOver 不再到来，而定时器仍在运行会让列表"自己滚动"；超过 300ms 无新
		// DragOver 事件即视为会话结束，停止滚动并收起提示
		if (Environment.TickCount64 - lastDragOverTick > 300) {
			StopDragScroll();
			return;
		}
		if (scrollViewer == null || dragScrollVelocity == 0) {
			StopDragScroll();
			return;
		}
		ScrollByPixels(dragScrollVelocity);
	}

	/// <summary>
	/// 按像素滚动列表（v1.2.0 提取，供即时滚动与 Timer 持续滚动共用）。
	/// 已到顶/底时停止自动滚动，避免空转
	/// </summary>
	private void ScrollByPixels(double delta) {
		if (scrollViewer == null) {
			return;
		}
		var newOffset = scrollViewer.VerticalOffset + delta;
		newOffset = Math.Clamp(newOffset, 0, scrollViewer.ScrollableHeight);
		if (Math.Abs(newOffset - scrollViewer.VerticalOffset) < 0.5) {
			StopDragScroll();  // 已到顶/底：停止，避免空转
			return;
		}
		scrollViewer.ScrollToVerticalOffset(newOffset);
	}

	private void StopDragScroll() {
		dragScrollVelocity = 0;
		// v1.2.19（M8）：停止滚动时收起边缘渐变提示
		SetDragScrollHint(false, false);
		if (dragScrollTimer != null) {
			dragScrollTimer.Stop();
			dragScrollTimer.Tick -= DragScrollTimer_OnTick;
			dragScrollTimer = null;
		}
	}

	/// <summary>
	/// v1.2.19（M8）：设定拖放边缘滚动的渐变提示可见性（顶部/底部各一枚，见 FileListView.xaml）。
	/// 模板元素缺失（异常情形）时静默跳过。
	/// </summary>
	private void SetDragScrollHint(bool top, bool bottom) {
		if (dragScrollHintTop != null) {
			dragScrollHintTop.Visibility = top ? Visibility.Visible : Visibility.Collapsed;
		}
		if (dragScrollHintBottom != null) {
			dragScrollHintBottom.Visibility = bottom ? Visibility.Visible : Visibility.Collapsed;
		}
	}

	/// <summary>
	/// v1.2.19（M4）：拖放源收到"取消"（Esc）或"放弃"时，立即停止边缘自动滚动。
	/// v1.2.9 已覆盖 OnDrop / OnDragLeave / 鼠标抬起等路径；此处补齐拖放源侧的
	/// OLE 取消通知路径（QueryContinueDrag），与 DragScrollTimer_OnTick 的
	/// 300ms 心跳超时构成双保险，消除"Esc 取消后定时器仍滚动"的残余窗口。
	/// </summary>
	protected override void OnQueryContinueDrag(QueryContinueDragEventArgs e) {
		base.OnQueryContinueDrag(e);
		if (e.EscapePressed || e.Action == DragAction.Cancel) {
			StopDragScroll();
		}
	}

	protected override void OnDragOver(DragEventArgs e) {
		e.Handled = true;
		isDragDropping = true;
		// v1.2.0：拖放边缘自动滚动（在早期 return 之前计算，保证任何拖放场景都有滚动能力）
		UpdateDragScroll(e.GetPosition(this));
		if (FileTabItem.DraggingFileTab != null || draggingPaths is not { Length: > 0 }) {  // B2-01: null or empty -> nothing to drag
			return;
		}
		var mouseItem = GetItemFromElement(e.OriginalSource);
		bool contains;
		string? destination;  // 拖放的目的地
		if (mouseItem != null) {
			destination = mouseItem.DisplayText;
			contains = draggingPathSet?.Contains(mouseItem.FullPath) ?? false;
		} else {
			if (FileView.PathType == PathType.Home) {
				e.Effects = DragDropEffects.None;
				if (prevDragOnItem != null) {
					prevDragOnItem.IsSelected = false;
					prevDragOnItem = null;
				}
				DragFilesPreview.Singleton.DragDropEffect = DragDropEffects.None;
				return;
			}
			destination = FullPath;
			contains = destination != null && (draggingPathSet?.Contains(destination) ?? false);
		}

		if (prevDragOnItem != mouseItem) {
			if (prevDragOnItem != null) {
				prevDragOnItem.IsSelected = false;
			}
		}

		var dragFilesPreview = DragFilesPreview.Singleton;
		// 同文件夹禁止移动：mouseItem 分支原用 DisplayText（仅名称）比较路径永不成立，须用 FullPath
		var sameFolder = mouseItem != null
			? Path.GetDirectoryName(draggingPaths[0]) == mouseItem.FullPath
			: Path.GetDirectoryName(draggingPaths[0]) == destination;
		if (contains || sameFolder) { // 自己不能往自己身上拖放，相同文件夹禁止移动
			dragFilesPreview.DragDropEffect = e.Effects = DragDropEffects.None;
			return;
		}

		if (mouseItem != null) {
			if (mouseItem is {IsFolder: false} and not FileItem {IsExecutable: true}) { // 不是可执行文件就禁止拖放
				e.Effects = DragDropEffects.None;
			} else {
				prevDragOnItem = mouseItem;
				mouseItem.IsSelected = true; // 让拖放到的item高亮
			}
		}

		dragFilesPreview.Destination = destination;
		if (mouseItem is FileItem { IsExecutable: true }) {
			// v1.4.7（F-021）：补 .L() 取本地化文案（"用 * 打开"，FormatOperation 需要 '*' 占位，
			// 原字面量 "DragOpenWith" 无 '*' → 清空 Inlines 后什么都没追加 → 操作提示文字空白）
			dragFilesPreview.OperationText = "DragOpenWith".L();
			dragFilesPreview.Icon = DragDropEffects.Move;
			dragFilesPreview.DragDropEffect = DragDropEffects.All;
		} else {
			dragFilesPreview.DragDropEffect = GetEffectWithKeyboard(e.Effects);
		}
	}

	protected override async void OnDrop(DragEventArgs e) {
		// v1.3.7（P2 修复）：把 try 边界扩到方法起点 —— 原实现只包了 await 那一段，
		// 而 `GetItemFromElement(...)?.FullPath`、`FullPath` 取值仍在 try 外，
		// 任一抛异常都会从 async void 逃逸成未处理异常（进程终止）
		try {
			StopDragScroll();  // v1.2.0：拖放完成，停止自动滚动
			isDragDropping = false;
			if (DataObjectContent.Drag == null) {
				return;
			}
			// 用带类型判断的 GetItemFromElement 取目标项：
			// 原先用 switch 表达式直接强转 Content/Item，在分组视图或虚拟化容器尚未生成时
			// 会抛 NullReferenceException / InvalidCastException；GetItemFromElement 内部用
			// 模式匹配 + 默认返回 null，天然安全
			var path = GetItemFromElement(e.OriginalSource)?.FullPath ?? FullPath;
			if (path == null) {
				return;
			}
			var affectedItems = await FileUtils.HandleDrop(DataObjectContent.Drag, path, GetEffectWithKeyboard(e.Effects));
			SelectItems(affectedItems?.Select(Path.GetFileName).Where(static s => !string.IsNullOrWhiteSpace(s))!);
		} catch (Exception ex) {
			App.Log("[FileListView] 拖放处理失败: " + ex.Message);
			Service.Resolve<ILoggerService>().Exception(ex);
		}
	}

	protected override void OnPreviewGiveFeedback(GiveFeedbackEventArgs e) {
		DragFilesPreview.MoveWithCursor();
	}

	protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) {
		base.OnRenderSizeChanged(sizeInfo);

		if (sizeInfo.WidthChanged && double.IsNaN(ItemWidth)) {
			OnPropertyChanged(nameof(ActualItemSize));
		}
	}

	/// <summary>
	/// 根据键盘按键决定要执行什么操作（Shift移动，Ctrl复制，Alt链接）
	/// </summary>
	/// <param name="effects"></param>
	/// <returns></returns>
	private static DragDropEffects GetEffectWithKeyboard(DragDropEffects effects) {
		var keyboard = Keyboard.PrimaryDevice;
		if (effects.HasFlag(DragDropEffects.Move)) {
			if (keyboard.IsKeyDown(Key.LeftShift) || keyboard.IsKeyDown(Key.RightShift)) {
				return DragDropEffects.Move;
			}
		} else if (effects.HasFlag(DragDropEffects.Copy)) {
			if (keyboard.IsKeyDown(Key.LeftCtrl) || keyboard.IsKeyDown(Key.RightCtrl)) {
				return DragDropEffects.Copy;
			}
		} else if (effects.HasFlag(DragDropEffects.Link)) {
			if (keyboard.IsKeyDown(Key.LeftAlt) || keyboard.IsKeyDown(Key.RightAlt)) {
				return DragDropEffects.Link;
			}
		}
		return effects.GetActualEffect();
	}

	public class ItemClickEventArgs : RoutedEventArgs {
		public FileListViewItem Item { get; }

		public ItemClickEventArgs(RoutedEvent e, FileListViewItem item) {
			RoutedEvent = e;
			Item = item;
		}
	}

	#region MenuItem点击事件，用Binding的话太浪费资源了
	private void Refresh_OnClick(object sender, RoutedEventArgs e) {
		ViewModel.Refresh();
	}

	private void NewFolder_OnClick(object sender, RoutedEventArgs e) {
		ViewModel.CreateCommand.Execute(CreateFolderItem.Singleton);
	}

	private void FormatDiskDrive_OnClick(object sender, RoutedEventArgs e) {
		// 先筛出所有被选中的磁盘项：原实现用 Where + Cast + ToList 三重链，
		// 在选中集较大时产生不必要的中间分配（选中项通常只有几十个，但这里是菜单命令路径，
		// 顺手改为单次遍历 + 预分配容量）
		var drives = new List<DiskDriveItem>();
		foreach (var item in ViewModel.SelectedItems) {
			if (item is DiskDriveItem drive) {
				drives.Add(drive);
			}
		}
		foreach (var drive in drives) {
			Shell32Interop.ShowFormatDriveDialog(drive.Drive);
		}
	}

	private void ChooseAnotherAppMenuItem_OnClick(object sender, RoutedEventArgs e) {
		if (openedContextMenu == null) {
			return;
		}
		openedContextMenu.IsOpen = false;
		// 判空：紧凑菜单模式下空白处右键时不会给菜单附加 FileItemProperty，
		// 原先的直接强转 + 取 FullPath 会抛 NullReferenceException
		if (openedContextMenu.GetValue(FileItemAttach.FileItemProperty) is not FileListViewItem item) {
			return;
		}
		var fullPath = item.FullPath;
		Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Shell32Interop.ShowOpenAsDialog(fullPath));
	}
	#endregion

	#region 名称列宽度自适应

	/// <summary>
	/// 本次显示使用的名称列宽度（null 表示按设置中的宽度显示）。
	/// 仅影响显示，不写入数据库：这样自动调整不会覆盖用户保存的列宽设置。
	/// </summary>
	private double? autoFitNameWidth;

	/// <summary>
	/// 用户是否在当前目录手动拖动过名称列宽度；拖动后本次不再自动调整（手动优先）。
	/// </summary>
	private bool userAdjustedNameWidth;

	/// <summary>
	/// 是否已完成本次目录的自动调整（避免重复计算）。
	/// </summary>
	private bool autoFitDone;

	/// <summary>
	/// 正在应用自适应宽度（用于区分"自己设置的宽度"与"用户拖动"）。
	/// </summary>
	private bool applyingAutoFit;

	/// <summary>
	/// 名称列宽度下限、上限与内容留白（像素）。
	/// 留白 = 图标列（30）+ 图标与文本间隙（约 8）+ 文本右侧余量（约 12）。
	/// </summary>
	private const double MinNameColumnWidth = 120;
	private const double MaxNameColumnWidth = 1000;
	private const double NameColumnPadding = 50;

	/// <summary>
	/// 名称列测量用字体，与列表项保持一致（12px 常规）。
	/// v0.1：改用全局 UI 字体栈（App.UiFontFamily），否则量宽按系统旧字体、渲染按新字体，列宽会失准。
	/// </summary>
	private static readonly Typeface NameColumnTypeface = new(App.UiFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

	/// <summary>
	/// 名称列宽度变化监听（用于识别用户手动拖动）。
	/// </summary>
	private static readonly DependencyPropertyDescriptor NameColumnWidthDescriptor =
		DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn))!;

	private GridViewColumn? watchedNameColumn;

	/// <summary>
	/// 适配周期计数：每次开始新一轮适配（切换目录/标签）都递增，
	/// 后台测量任务完成时若计数已变化，说明目录已切换，丢弃过期结果。
	/// </summary>
	private int autoFitGeneration;

	private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) {
		if (e.PropertyName == nameof(FileTabViewModel.IsLoading)) {
			if (ViewModel is { IsLoading: true }) {
				// 开始加载目录（进入新目录或刷新）：开启新一轮适配周期。
				// 必须在每次加载时重置——否则首次加载（如主页）适配过后，
				// 同一标签内切换到其它目录将不再适配，导致长文件名仍被截断
				BeginAutoFitCycle();
			} else if (ViewModel is { IsLoading: false }) {
				TryAutoFitNameColumn();
				// v1.2.19（M3）：目录加载完成——校正"已剪切待粘贴"条目的半透明显示
				// （切走再切回目录 / 列表刷新后，被剪切的条目仍保持变暗；未命中项自动复位）
				CutStateTracker.Apply(ViewModel.Items);
			}
		} else if (e.PropertyName == nameof(FileTabViewModel.IsSleeping) && ViewModel is { IsSleeping: false }) {
			// 标签从休眠中唤醒：目录内容将被重新加载，开启新一轮适配周期
			BeginAutoFitCycle();
		} else if (e.PropertyName == nameof(FileTabViewModel.IsPreviewPaneOpen)) {
			// v1.2.16：预览面板开关改变列表可用宽度 → 重新适配名称列。
			// 否则列总宽（按旧宽度算出）超出收缩后的可视区，右侧列溢出绘制到预览面板区域。
			autoFitDone = false;          // 允许本轮重新适配
			autoFitGeneration++;          // 使在途的旧测量结果失效
			// 等布局完成后测量（Loaded 优先级低于布局，确保 contentPanel 已为新宽度）
			Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(TryAutoFitNameColumn));
		} else if (e.PropertyName == nameof(FileTabViewModel.PreviewPaneWidth)) {
			// v1.2.16：拖动预览分隔条改变列表宽度 → 防抖后重适配（拖动过程高频触发）
			ScheduleWidthChangeAutoFit();
		}
	}

	/// <summary>
	/// v1.2.16：列表可用宽度变化的防抖重适配定时器（预览面板开关 / 拖动分隔条）。
	/// </summary>
	private DispatcherTimer? widthChangeAutoFitTimer;

	/// <summary>
	/// v1.2.16：宽度变化后延迟 250ms 重适配名称列（拖动分隔条时合并高频触发）。
	/// </summary>
	private void ScheduleWidthChangeAutoFit() {
		if (widthChangeAutoFitTimer == null) {
			widthChangeAutoFitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
			widthChangeAutoFitTimer.Tick += (_, _) => {
				widthChangeAutoFitTimer!.Stop();
				autoFitDone = false;
				autoFitGeneration++;
				TryAutoFitNameColumn();
			};
		}
		widthChangeAutoFitTimer.Stop();
		widthChangeAutoFitTimer.Start();
	}

	/// <summary>
	/// 开启新一轮适配周期：允许重新测量，但保留当前列宽（避免加载过程中列宽跳变）。
	/// </summary>
	private void BeginAutoFitCycle() {
		autoFitDone = false;
		userAdjustedNameWidth = false;
		autoFitGeneration++;
	}

	/// <summary>
	/// 完全重置自适应状态（切换标签页时调用，同时清除列宽覆盖）
	/// </summary>
	private void ResetNameColumnAutoFit() {
		autoFitNameWidth = null;
		BeginAutoFitCycle();
	}

	/// <summary>
	/// 目录加载完成后，按最长文件名计算名称列宽度。
	/// 仅当：详细信息视图 + 设置开启 + 用户未手动调整过该列 时生效。
	/// </summary>
	private void TryAutoFitNameColumn() {
		if (autoFitDone || userAdjustedNameWidth) {
			return;  // 本轮已适配过，或用户手动调整过
		}
		if (View is not GridView || ViewModel == null || FileView == null) {
			return;  // 仅详细信息视图需要列宽
		}
		if (FileView.FileViewType != FileViewType.Details) {
			return;
		}
		if (!Settings.Current[Settings.CommonSettings.AutoFitNameColumn].AsBoolean(true)) {
			return;  // 设置中已关闭
		}
		var items = ViewModel.Items;
		if (items.Count == 0) {
			return;
		}
		autoFitDone = true;

		// v1.4.7（PF-019）：不再全量快照 + 全量测量，只取显示文本最长的 K 项——
		// 最长项一定在候选里，结果与"全量测量最大值"语义一致（仅按字符数近似，
		// 极少数宽窄字符组合可能略低估，K=32 足够覆盖）；同时省掉大目录 ToArray 分配。
		const int maxMeasureCount = 32;
		var longestTexts = new List<string>(Math.Min(maxMeasureCount, items.Count) + 1);
		var minLength = int.MaxValue;
		var minIndex = 0;
		foreach (var item in items) {
			var text = item.DisplayText;
			if (string.IsNullOrEmpty(text)) {
				continue;
			}
			if (longestTexts.Count < maxMeasureCount) {
				longestTexts.Add(text);
				if (text.Length < minLength) {
					minLength = text.Length;
					minIndex = longestTexts.Count - 1;
				}
			} else if (text.Length > minLength) {
				longestTexts[minIndex] = text;
				minLength = int.MaxValue;
				for (var i = 0; i < longestTexts.Count; i++) {
					if (longestTexts[i].Length < minLength) {
						minLength = longestTexts[i].Length;
						minIndex = i;
					}
				}
			}
		}
		if (longestTexts.Count == 0) {
			return;
		}
		var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
		var availableWidth = contentPanel.ActualWidth;
		var generation = ++autoFitGeneration;
		_ = Task.Run(() => MeasureNameColumnWidth(longestTexts, dpi)).ContinueWith(t => {
			// v1.3.7（P2 修复）：失败时原先直接 return —— 名称列宽静默不适配（用户可见但无原因），
			// 异常也无人观察（只在 GC 时进 UnobservedTaskException）
			if (t.IsFaulted) {
				App.Log("[AutoFit] 名称列宽度测量失败（忽略本次适配）: "
					+ (t.Exception?.GetBaseException().Message ?? "未知"));
				return;
			}
			if (t.Status != TaskStatus.RanToCompletion) {
				return;
			}
			Dispatcher.BeginInvoke(DispatcherPriority.Background, () => {
				if (generation != autoFitGeneration) {
					return;  // 目录已切换，丢弃过期结果
				}
				ApplyAutoFitNameColumnWidth(t.Result, availableWidth);
			});
		}, TaskScheduler.Default);
	}

	/// <summary>
	/// 测量显示文本所需的最大宽度（不含图标占位）。
	/// v1.4.7（PF-019）：入参改为已挑选的"最长 K 项"文本（见 TryAutoFitNameColumn）。
	/// </summary>
	private static double MeasureNameColumnWidth(IReadOnlyList<string> texts, double dpi) {
		double max = 0;
		foreach (var text in texts) {
			if (string.IsNullOrEmpty(text)) {
				continue;
			}
			try {
				var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
					NameColumnTypeface, 12, Brushes.Black, dpi);
				if (formatted.Width > max) {
					max = formatted.Width;
				}
			} catch {
				// 单个条目测量失败（异常字符等）不影响整体
			}
			if (max >= MaxNameColumnWidth) {
				break;  // 已达上限，无需继续测量
			}
		}
		return max;
	}

	/// <summary>
	/// 应用测量结果：更新列宽（不持久化）
	/// </summary>
	private void ApplyAutoFitNameColumnWidth(double measuredTextWidth, double availableWidth) {
		// v1.4.7（F-023）：已卸载（标签切走/关闭）后不得再改列/重新挂 DPD 监听（否则控件/VM 泄漏）
		if (!IsLoaded) {
			return;
		}
		if (userAdjustedNameWidth || View is not GridView gridView || gridView.Columns.Count == 0) {
			return;
		}
		if (measuredTextWidth <= 0) {
			return;
		}
		var width = Math.Min(measuredTextWidth + NameColumnPadding, MaxNameColumnWidth);
		// v1.2.16：扣除名称列之外的其他列（修改日期/类型/大小）实际占用宽度。
		// 原先只约束"名称列 ≤ 可视宽度"，未扣除其他列 → 列总宽超出可视区，
		// 表现为列表右侧列内容溢出绘制到预览面板区域（用户报告的"预览栏错位"）。
		double otherColumnsWidth = 0;
		for (var i = 1; i < gridView.Columns.Count; i++) {
			var cw = gridView.Columns[i].ActualWidth;
			otherColumnsWidth += cw > 1 ? cw : gridView.Columns[i].Width;
		}
		// 名称列上限 = 可视宽度 - 其他列总宽 - 余量；不超出列表可视宽度，避免出现水平滚动条
		var budget = availableWidth - otherColumnsWidth - 20;
		if (availableWidth > MinNameColumnWidth) {
			width = Math.Min(width, Math.Max(budget, MinNameColumnWidth));
		}
		width = Math.Max(width, MinNameColumnWidth);
		var oldWidth = gridView.Columns[0].Width;
		if (Math.Abs(width - oldWidth) < 8) {
			return;  // 差异过小，不重建列（避免闪烁）
		}
		autoFitNameWidth = width;
		applyingAutoFit = true;
		try {
			// v1.4.7（PF-037）：直接改名称列宽度，不再经 Converter 全量 Clear + 重建全部列；
			// 仅列集合为空（异常态）时回退重建路径
			if (gridView.Columns.Count == 0) {
				columnsConverter.Convert(gridView.Columns, FileView!, autoFitNameWidth);
				WatchNameColumn(gridView.Columns);
			} else {
				gridView.Columns[0].Width = width;
			}
			App.Log("[NameColumn] 已适配：最长名称=" + measuredTextWidth.ToString("F0") + "px 列宽 "
				+ oldWidth.ToString("F0") + "→" + width.ToString("F0") + "px"
				+ App.ConsumeStartupMarkSuffix());  // 启动期首次适配附带累计耗时（定位冷启动瓶颈）
			ScheduleIconStatsLog();  // B2 基线：延迟输出图标加载统计（懒加载在渲染后才触发）
		} finally {
			applyingAutoFit = false;
		}
	}

	/// <summary>
	/// 监听名称列宽度变化，以识别用户手动拖动（拖动后该目录不再自动调整）
	/// </summary>
	private void WatchNameColumn(GridViewColumnCollection columns) {
		UnwatchNameColumn();
		if (columns.Count == 0) {
			return;
		}
		watchedNameColumn = columns[0];
		NameColumnWidthDescriptor.AddValueChanged(watchedNameColumn, NameColumn_OnWidthChanged);
	}

	private void UnwatchNameColumn() {
		if (watchedNameColumn != null) {
			NameColumnWidthDescriptor.RemoveValueChanged(watchedNameColumn, NameColumn_OnWidthChanged);
			watchedNameColumn = null;
		}
	}

	private void NameColumn_OnWidthChanged(object? sender, EventArgs e) {
		if (applyingAutoFit) {
			return;  // 自己设置宽度导致的变化
		}
		userAdjustedNameWidth = true;  // 用户拖动过，本次目录不再自动调整
	}

	#endregion

	/// <summary>
	/// B2 性能基线：图标统计输出次数上限（避免频繁导航时刷屏，只在前 8 次目录加载后输出）
	/// </summary>
	private static int iconStatsLogCount;

	/// <summary>
	/// B2 性能基线：快照定时器引用（必须保持强引用！
	/// System.Threading.Timer 若无外部引用会被 GC 回收，回调不再触发——首版遗漏此点导致快照丢失）
	/// </summary>
	private static System.Threading.Timer? iconStatsTimer;

	/// <summary>
	/// B2 性能基线：首屏渲染后延迟 5 秒输出图标加载统计。
	/// 图标是懒加载（列表项被渲染、绑定访问 Icon 时才发起），立刻输出会得到零值；
	/// 延迟 5 秒可捕获"首屏渲染后图标加载批次"的真实成本（请求数 × 均等待）。
	/// </summary>
	private static void ScheduleIconStatsLog() {
		if (Interlocked.Increment(ref iconStatsLogCount) > 8) {
			return;
		}
		// 一次性 Timer（回调在非 UI 线程；App.Log 自身线程安全）；
		// 存到静态字段防 GC 回收（见字段注释）
		iconStatsTimer = new System.Threading.Timer(_ => {
			App.Log("[IconStats] 首屏后5秒: " + ExplorerX.Shell32.Shell32Interop.IconStatsSnapshot()
				+ " | " + ExplorerX.Utils.IconHelper.IconLoadStatsSnapshot());
		}, null, 5000, System.Threading.Timeout.Infinite);
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	[NotifyPropertyChangedInvocator]
	protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) {
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}
}
