using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ExplorerX.Command;
using ExplorerX.ViewModels;
using ExplorerX.Win32;
using HandyControl.Controls;
using HandyControl.Interactivity;
using HandyControl.Tools;

namespace ExplorerX.Views.Controls; 

public class FileTabItem : TabItem {
	/// <summary>
	/// 当前正在Drag的tab
	/// </summary>
	public static FileTabItem? DraggingFileTab { get; private set; }
	/// <summary>
	/// 拖动标签的目标
	/// </summary>
	public static FileTabControl? DragTabDestination { get; set; }
	/// <summary>
	/// Continue设为结束DragDrop
	/// </summary>
	public static DispatcherFrame? DragFrame { get; private set; }
	/// <summary>
	/// Drag结束时触发，之后会清除所有事件
	/// </summary>
	public static event Action? DragEnd;

	private static DragPreviewWindow? dragTabPreviewWindow;

	public static readonly DependencyProperty CanMoveToNewWindowProperty = DependencyProperty.Register(
		nameof(CanMoveToNewWindow), typeof(bool), typeof(FileTabItem), new PropertyMetadata(default(bool)));

	public bool CanMoveToNewWindow {
		get => (bool)GetValue(CanMoveToNewWindowProperty);
		set => SetValue(CanMoveToNewWindowProperty, value);
	}

	public static readonly DependencyProperty CanSplitScreenProperty = DependencyProperty.Register(
		nameof(CanSplitScreen), typeof(bool), typeof(FileTabItem), new PropertyMetadata(default(bool)));

	public bool CanSplitScreen {
		get => (bool)GetValue(CanSplitScreenProperty);
		set => SetValue(CanSplitScreenProperty, value);
	}

	/// <summary>
	/// v1.4.6 修复"固定/取消固定标签页"菜单双显：
	/// 菜单项 Visibility 由原两级 CLR 属性路径 {Binding ViewModel.IsPinned}
	/// 改为绑定本 DP（ItemContainerStyle Setter 从 FileTabViewModel.IsPinned 传入）。
	/// 原路径经 ViewModel 属性强转 (FileTabViewModel)DataContext，任一环节求值失败
	/// （如容器重建窗口期）即绑定失败，转换器不执行，Visibility 保持依赖属性默认值
	/// Visible → 两个菜单项同时可见。改为与 CanSplitScreen/CanMoveToNewWindow
	/// 完全同款的单段 DP 绑定形态（v1.4.5 复测已证实该形态可靠）。
	/// </summary>
	public static readonly DependencyProperty IsPinnedProperty = DependencyProperty.Register(
		nameof(IsPinned), typeof(bool), typeof(FileTabItem), new PropertyMetadata(default(bool)));

	public bool IsPinned {
		get => (bool)GetValue(IsPinnedProperty);
		set => SetValue(IsPinnedProperty, value);
	}

	public FileTabViewModel ViewModel => (FileTabViewModel)DataContext;

	/// <summary>
	///     动画速度
	/// </summary>
	private const int AnimationSpeed = 150;

	/// <summary>
	///     选项卡拖动等待距离（在鼠标移动了超过20个像素无关单位后，选项卡才开始被拖动）
	/// </summary>
	private const double WaitLength = 20;

	/// <summary>
	///     选项卡是否处于拖动状态
	/// </summary>
	private static bool isItemDragging;

	public static readonly RoutedEvent TabCommandEvent = EventManager.RegisterRoutedEvent("TabCommand", RoutingStrategy.Bubble, typeof(EventHandler), typeof(FileTabItem));

	public event EventHandler TabCommand {
		add => AddHandler(TabCommandEvent, value);
		remove => RemoveHandler(TabCommandEvent, value);
	}

	/// <summary>
	///     当前编号
	/// </summary>
	private int currentIndex;

	/// <summary>
	///     拖动中的选项卡坐标
	/// </summary>
	private Point dragPoint;

	/// <summary>
	///     v1.4.7（PF-039）：拖拽中的位移变换（复用同一实例，避免每个 MouseMove 都 new TranslateTransform）
	/// </summary>
	private TranslateTransform? dragTransform;

	/// <summary>
	///     选项卡是否已经被拖动
	/// </summary>
	private bool isDragged;

	/// <summary>
	///     选项卡是否处于拖动状态
	/// </summary>
	private bool isDragging;

	/// <summary>
	///     选项卡是否等待被拖动
	/// </summary>
	private bool isWaiting;

	/// <summary>
	///     左侧可移动的最大值
	/// </summary>
	private double maxMoveLeft;

	/// <summary>
	///     右侧可移动的最大值
	/// </summary>
	private double maxMoveRight;

	/// <summary>
	///     鼠标按下时选项卡横向偏移
	/// </summary>
	private double mouseDownOffsetX;

	/// <summary>
	///     鼠标按下相对于TabBorder的坐标
	/// </summary>
	private Point mouseDownPoint;

	/// <summary>
	///     鼠标按下时相对于被拖动Tab的坐标
	/// </summary>
	private Point mouseDownTabPoint;

	private FileTabPanel? fileTabPanel;

	private Grid templateRoot = null!;

	private static readonly DoubleAnimation TabShowAnimation = CreateTabShowAnimation();

	/// <summary>
	/// 创建标签出现动画并冻结。
	/// 冻结的 Freezable 不再有变更通知开销，且可安全跨线程/多实例共用
	/// （静态共享对象未冻结时，WPF 每次使用都要做线程亲和性检查）
	/// </summary>
	private static DoubleAnimation CreateTabShowAnimation() {
		var animation = new DoubleAnimation(1d, new Duration(TimeSpan.FromMilliseconds(300))) {
			EasingFunction = new SineEase {
				EasingMode = EasingMode.EaseIn
			}
		};
		animation.Freeze();
		return animation;
	}

	public FileTabItem() {
		CommandBindings.Add(new CommandBinding(ControlCommands.Close, (_, _) => Close()));
		CommandBindings.Add(new CommandBinding(ControlCommands.CloseOther, (_, _) => TabControlParent?.CloseOtherItems(this)));
		PinTabCommand = new SimpleCommand(TogglePin);
		Loaded += (s, _) => {
			var tab = (FileTabItem)s;
			if (tab.ViewModel.PlayTabAnimation) {
				tab.BeginAnimation(OpacityProperty, TabShowAnimation);
				tab.ViewModel.PlayTabAnimation = false;
			} else {
				tab.Opacity = 1d;
			}
		};
	}

	/// <summary>
	/// 固定/取消固定当前标签页（右键菜单命令）
	/// </summary>
	public SimpleCommand PinTabCommand { get; }

	private void TogglePin() {
		var parent = TabControlParent;
		var viewModel = ViewModel;
		if (parent == null || viewModel == null) {
			return;
		}
		if (viewModel.IsPinned) {
			parent.UnpinTab(viewModel);
		} else {
			parent.PinTab(viewModel);
		}
	}

	public override void OnApplyTemplate() {
		base.OnApplyTemplate();
		ContextMenu!.DataContext = this;
		templateRoot = (Grid)GetTemplateChild("templateRoot")!;
		templateRoot.DragEnter += (_, args) => FileTabControl.TabItem_OnDrag(this, args);
		templateRoot.DragOver += (_, args) => FileTabControl.TabItem_OnDrag(this, args);
		templateRoot.Drop += (_, args) => FileTabControl.TabItem_OnDrop(this, args);
	}

	/// <summary>
	///     选项卡宽度
	/// </summary>
	public double ItemWidth { get; internal set; }

	/// <summary>
	///     目标横向位移
	/// </summary>
	internal double TargetOffsetX { get; set; }

	/// <summary>
	///     标签容器
	/// </summary>
	internal FileTabPanel? FileTabPanel {
		get {
			if (fileTabPanel == null && TabControlParent != null) {
				fileTabPanel = TabControlParent.HeaderPanel;
			}

			return fileTabPanel;
		}
		set => fileTabPanel = value;
	}

	/// <summary>
	///     当前编号
	/// </summary>
	internal int CurrentIndex {
		get => currentIndex;
		set {
			if (currentIndex == value || value < 0) {
				return;
			}
			var oldIndex = currentIndex;
			currentIndex = value;
			UpdateItemOffsetX(oldIndex);
		}
	}

	private FileTabControl? TabControlParent => ItemsControl.ItemsControlFromItemContainer(this) as FileTabControl;

	/// <summary>
	///     更新选项卡横向偏移
	/// </summary>
	/// <param name="oldIndex"></param>
	private void UpdateItemOffsetX(int oldIndex) {
		if (!isDragging || FileTabPanel == null || CurrentIndex >= FileTabPanel.ItemDict.Count) {
			return;
		}

		var moveItem = FileTabPanel.ItemDict[CurrentIndex];
		moveItem.CurrentIndex -= CurrentIndex - oldIndex;
		var offsetX = moveItem.TargetOffsetX;
		var resultX = offsetX + (oldIndex - CurrentIndex) * ItemWidth;
		FileTabPanel.ItemDict[CurrentIndex] = this;
		FileTabPanel.ItemDict[moveItem.CurrentIndex] = moveItem;
		moveItem.CreateAnimation(offsetX, resultX);
	}

	protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) {
		base.OnMouseRightButtonDown(e);

		if (VisualTreeHelper.HitTest(this, e.GetPosition(this)) == null) {
			return;
		}
		IsSelected = true;
		Focus();
	}

	protected override void OnHeaderChanged(object oldHeader, object newHeader) {
		base.OnHeaderChanged(oldHeader, newHeader);

		if (FileTabPanel != null) {
			InvalidateMeasure();
		}
	}

	/// <summary>
	/// 关闭本标签页（点 × 或中键）。
	/// async void 必须自带异常保护：关标签会走完整的资源释放链
	/// （监视器、zip 流、数据库、视图缓存），任一环节异常逃逸即终止进程。
	/// 另外 ItemFromContainer 在容器已被移除时返回 DependencyProperty.UnsetValue，
	/// 直接强转会抛 InvalidCastException，故一并判空。
	/// </summary>
	internal async void Close() {
		var parent = TabControlParent;
		if (parent == null) {
			return;
		}
		try {
			var raw = parent.ItemContainerGenerator.ItemFromContainer(this);
			if (raw is not FileTabViewModel item) {
				// 容器已不在生成器中的瞬态（如连续点击关闭）：退回用 DataContext，避免回调丢失
				item = ViewModel;
				if (item == null) {
					return;
				}
			}
			if (!await parent.HandleTabClosing(item)) {
				return;
			}

			FileTabPanel?.SetValue(FileTabPanel.FluidMoveDurationPropertyKey, new Duration(TimeSpan.FromMilliseconds(200)));
			parent.IsInternalAction = true;

			parent.GetActualList().Remove(item);
			FileTabControl.CachedViews.Remove(item);  // 防静态字典泄漏 FileViewGrid
			// B2-09: the IsInternalAction flag set above suppresses OnItemsChanged persistence on this
			// path (X button / middle click / menu close); persist here so closing a pinned tab is
			// reflected in the cross-session memory immediately
			FileTabControl.PersistPinnedPaths();
		} catch (Exception ex) {
			App.Log("[FileTabItem] 关闭标签页失败: " + ex.Message);
		}
	}

	protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) {
		base.OnMouseLeftButtonDown(e);

		if (VisualTreeHelper.HitTest(this, e.GetPosition(this)) == null) {
			return;
		}

		// 所有TabItem放在这个里边
		var parent = TabControlParent;
		if (parent == null) {
			return;
		}

		var parentBorder = parent.TabBorder;
		if (!isItemDragging && !isDragging) {
			if (ViewModel is { IsPinned: true }) {
				return;  // 固定标签保持在最左侧，不允许拖动（与主流浏览器一致）
			}
			FileTabPanel?.SetValue(FileTabPanel.FluidMoveDurationPropertyKey, new Duration(TimeSpan.FromSeconds(0)));
			mouseDownOffsetX = RenderTransform.Value.OffsetX;
			var mx = TranslatePoint(new Point(), parentBorder).X;
			mouseDownPoint = e.GetPosition(parentBorder);
			mouseDownTabPoint = e.GetPosition(this);
			StartDrag(parentBorder, mouseDownPoint, CalLocationIndex(mx));
		}
	}

	internal void StartDrag(Border parent, Point mouseDownPoint, int mouseDownIndex) {
		maxMoveLeft = -mouseDownIndex * ItemWidth - mouseDownOffsetX;
		maxMoveRight = parent.ActualWidth - ActualWidth + maxMoveLeft;

		isDragging = true;
		isItemDragging = true;
		isWaiting = true;
		dragPoint = mouseDownPoint;
		CaptureMouse();
	}

	protected override void OnMouseMove(MouseEventArgs e) {
		base.OnMouseMove(e);

		if (DraggingFileTab != null) {
			dragTabPreviewWindow?.MoveWithCursor();
			if (Mouse.LeftButton != MouseButtonState.Pressed || Keyboard.IsKeyDown(Key.Escape)) {
				EndDrag();
			}
			return;
		}

		if (isItemDragging && isDragging) {
			var tabControl = TabControlParent;
			if (tabControl == null) {
				return;
			}

			var parent = tabControl.TabBorder;
			var subX = TranslatePoint(new Point(), parent).X;
			CurrentIndex = CalLocationIndex(subX);

			var p = e.GetPosition(parent);

			var subLeft = p.X - dragPoint.X;
			var subTop = p.Y - dragPoint.Y;

			if (Math.Abs(subLeft) <= WaitLength && Math.Abs(subTop) <= WaitLength && isWaiting) {
				return;
			}

			isWaiting = false;
			isDragged = true;
			tabControl.NewTabButton.Visibility = Visibility.Hidden;

			double left;
			var totalLeft = p.X - mouseDownPoint.X;
			if (totalLeft < maxMoveLeft) {
				left = maxMoveLeft + mouseDownOffsetX;
			} else if (totalLeft > maxMoveRight) {
				left = maxMoveRight + mouseDownOffsetX;
			} else {
				left = subLeft + RenderTransform.Value.OffsetX;
			}
#if DEBUG
			Trace.WriteLine($"{p.X} {left} {totalLeft} {maxMoveLeft} {maxMoveRight}");
#endif

			// v1.4.7（PF-039）：复用同一个 TranslateTransform 只改 X（原每个 MouseMove 都 new 一个变换对象）
			dragTransform ??= new TranslateTransform(left, 0);
			dragTransform.X = left;
			if (!ReferenceEquals(RenderTransform, dragTransform)) {
				RenderTransform = dragTransform;
			}
			dragPoint = p;

			// 恢复被 return 短路的跨窗口拖拽逻辑（配套 DragPreviewWindow/DragTabDestination/ContinueDrag 均完整）
			if (p.X < 0 || p.X > parent.ActualWidth || p.Y < -10 || p.Y > parent.ActualHeight + 10) {  // 开始拖动标签页
				DraggingFileTab = this;
				Opacity = 0d;  // 不能设置Visibility = Hidden; 会导致MouseCapture被取消
				// 把Child给DragDropWindow显示
				dragTabPreviewWindow = DragPreviewWindow.Show((Grid)GetVisualChild(0), mouseDownTabPoint);
				// isItemDragging = isDragging = false 防止继续响应Move事件
				isItemDragging = isDragging = false;
				// B2-10: destination unknown after leaving the tab bar - the real target TabControl
				// sets it (TabBorder_OnMouseEnter) or SplitGrid.Split does; null means "back to origin"
				DragTabDestination = null;
				DragFrame = new DispatcherFrame();
				try {
					Dispatcher.PushFrame(DragFrame);

					ReleaseMouseCapture();
					DragFrame = null;

					dragTabPreviewWindow.Close();
					dragTabPreviewWindow = null;

					DragEnd?.Invoke();
					DragEnd = null;

					if (DragTabDestination != null && DragTabDestination != tabControl) {  // 目标不是当前的TabControl
						IEditableCollectionView items = tabControl.Items;
						if (items.CanRemove) {
							items.Remove(DataContext);
						}
						tabControl.NewTabButton.Visibility = Visibility.Visible;
						tabControl.HandleTabMoved(ViewModel);
						ContinueDrag(e, DragTabDestination.TabBorder);
					} else {
						Opacity = 1d;
						// B2-10: only re-arm dragging when the left button is still pressed AND the drag
						// is still active; otherwise reset and land. The old unconditional ContinueDrag
						// re-captured the mouse after release (tab stuck to the cursor until next click).
						if (Mouse.LeftButton == MouseButtonState.Pressed && isItemDragging) {
							ContinueDrag(e, parent);
						} else {
							EndDrag();
						}
					}

					DraggingFileTab = null;
				} finally {
					// B2-10: reset the drag statics on every exit (normal or exception) so dirty state
					// cannot wedge later drag operations or leave the preview window on screen
					DragTabDestination = null;
					if (DragFrame != null) {
						DragFrame.Continue = false;
						DragFrame = null;
					}
					if (dragTabPreviewWindow != null) {
						try {
							dragTabPreviewWindow.Close();
						} catch (Exception ex) {
							App.Log("[FileTabItem] close drag preview failed: " + ex.Message);
						}
						dragTabPreviewWindow = null;
					}
					DraggingFileTab = null;
				}
			}
		}
	}

	private void ContinueDrag(MouseEventArgs e, Border parent) {
		// 这里使用e.GetPosition(parent)获取到的是错误的结果，此时Mouse坐标被错误地认为位于屏幕的左上角
		Win32Interop.GetCursorPos(out var mousePoint);
		var parentPoint = e.GetPosition(parent);
		mouseDownPoint = new Point(mousePoint.x + parentPoint.X, mousePoint.y + parentPoint.Y);
		var left = mouseDownPoint.X - ActualWidth / 2;
		if (left < 0) {
			left = 0;
		} else if (left > parent.ActualWidth) {
			left = parent.ActualWidth;
		}
		CurrentIndex = CalLocationIndex(left);
		mouseDownOffsetX = left - currentIndex * ItemWidth;
		RenderTransform = new TranslateTransform(mouseDownOffsetX, 0);
		StartDrag(parent, mouseDownPoint, currentIndex);
		isWaiting = false;
	}

	protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) {
		base.OnMouseLeftButtonUp(e);
		ReleaseMouseCapture();
		EndDrag();
	}

	private void EndDrag() {
		if (DragFrame != null) {
			DragFrame.Continue = false;
		}

		isDragging = false;
		isItemDragging = false;
		
		if (isDragged) {
			isDragged = false;

			var parent = TabControlParent;
			if (parent == null) {
				return;
			}
			if (DraggingFileTab != null && DragTabDestination != null && DragTabDestination != parent) {  // B2-10: null destination = return to origin - allow landing
				return;
			}

			var subX = TranslatePoint(new Point(), parent).X;
			var index = CalLocationIndex(subX);
			var left = index * ItemWidth + 8;
			var offsetX = RenderTransform.Value.OffsetX;
			CreateAnimation(offsetX, offsetX - subX + left, index);
		}
	}

	protected override void OnMouseDown(MouseButtonEventArgs e) {
		if (e.ChangedButton == MouseButton.Middle && e.ButtonState == MouseButtonState.Pressed) {
			Close();
		}
	}

	/// <summary>
	///     创建动画
	/// </summary>
	internal void CreateAnimation(double offsetX, double resultX, int index = -1) {
		var parent = TabControlParent;
		if (parent == null) {
			return;
		}

		void AnimationCompleted() {
			RenderTransform = new TranslateTransform(resultX, 0);
			if (index == -1) {
				return;
			}

			var list = parent.GetActualList();
			var item = parent.ItemContainerGenerator.ItemFromContainer(this);
			if (item == null) {
				return;
			}
			
			parent.IsInternalAction = true;

			var indexOf = list.IndexOf(item);
			if (indexOf != -1 && indexOf != index) {
				list.Remove(item);
				parent.IsInternalAction = true;
				// index 是 150ms 落位动画开始时算出的，期间若有关闭标签的操作会让 Count 变小，
				// 直接 Insert 会抛 ArgumentOutOfRangeException ——
				// 而这段代码位于动画 Completed 回调中，异常逃逸即终止进程
				list.Insert(Math.Min(index, list.Count), item);
			}

			var fileTabPanel = FileTabPanel;
			if (fileTabPanel != null) {
				fileTabPanel.SetValue(FileTabPanel.FluidMoveDurationPropertyKey, new Duration(TimeSpan.FromMilliseconds(0)));
				fileTabPanel.Measure(new Size(fileTabPanel.DesiredSize.Width, ActualHeight));
			}

			Focus();
			IsSelected = true;

			if (!IsMouseCaptured) {
				parent.SetCurrentValue(Selector.SelectedIndexProperty, currentIndex);
			}

			parent.NewTabButton.Visibility = Visibility.Visible;
		}

		TargetOffsetX = resultX;

		var animation = AnimationHelper.CreateAnimation(resultX, AnimationSpeed);
		animation.FillBehavior = FillBehavior.Stop;
		animation.Completed += (_, _) => AnimationCompleted();
		var f = new TranslateTransform(offsetX, 0);
		RenderTransform = f;
		f.BeginAnimation(TranslateTransform.XProperty, animation, HandoffBehavior.Compose);
	}

	/// <summary>
	///     计算选项卡当前合适的位置编号
	/// </summary>
	/// <param name="left"></param>
	/// <returns></returns>
	private int CalLocationIndex(double left) {
		if (isWaiting) {
			return CurrentIndex;
		}

		var parent = TabControlParent;
		if (parent == null) {
			return 0;
		}

		var maxIndex = parent.Items.Count - 1;
		var div = (int)(left / ItemWidth);
		var rest = left % ItemWidth;
		var result = rest / ItemWidth > .5 ? div + 1 : div;

		return result > maxIndex ? maxIndex : result;
	}
}
