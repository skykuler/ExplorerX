using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using ExplorerX.Command;
using ExplorerX.Utils;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 带有动画、可收起的TabControl
/// </summary>
public class FluentTabControl : TabControl {
	public static readonly DependencyProperty CanDeselectProperty = DependencyProperty.Register(
		nameof(CanDeselect), typeof(bool), typeof(FluentTabControl), new PropertyMetadata(default(bool)));

	/// <summary>
	/// 是否可以再次点击TabItem取消选择
	/// </summary>
	public bool CanDeselect {
		get => (bool)GetValue(CanDeselectProperty);
		set => SetValue(CanDeselectProperty, value);
	}

	/// <summary>
	/// 附加属性（v1.2.11）：标记"已选中时重复点击不取消选中"的 TabItem。
	/// 侧边栏"桌面"入口需要常驻选中态（用户反馈：点击后需看到与"此电脑"一致的选中特征）；
	/// 而 CanDeselect=true 时重复点击会把选中取消（SelectedIndex=-1 → 侧边栏收起）。
	/// 被标记的 TabItem 保持选中，其重复点击语义（如重新导航到桌面）由使用方
	/// 在自己的点击事件里实现（见 MainWindow 的桌面 Header 点击处理）
	/// </summary>
	public static readonly DependencyProperty KeepSelectedOnRepeatClickProperty = DependencyProperty.RegisterAttached(
		"KeepSelectedOnRepeatClick", typeof(bool), typeof(FluentTabControl), new PropertyMetadata(default(bool)));

	public static bool GetKeepSelectedOnRepeatClick(DependencyObject element) =>
		(bool)element.GetValue(KeepSelectedOnRepeatClickProperty);

	public static void SetKeepSelectedOnRepeatClick(DependencyObject element, bool value) =>
		element.SetValue(KeepSelectedOnRepeatClickProperty, value);

	public SimpleCommand TabItemPreviewMouseDownCommand { get; }
	public SimpleCommand TabItemPreviewMouseUpCommand { get; }

	private TabItem? mouseDownFileTabItem;
	private Point mouseDownPoint;
	private Border? contentPanel;
	private FluentBorder? fluentBorder;
	private readonly Storyboard storyboard;
	private int? targetIndex;
	// 冻结的 Freezable：静态共享缓动函数不再有变更通知开销，且可安全跨线程/多实例共用
	// v1.4.7（F-028）：三处重复的 CreateFrozenCubicEase 已提取到 AnimationHelper
	private static readonly CubicEase CubicEase = AnimationHelper.CreateFrozenCubicEase();

	public FluentTabControl() {
		TabStripPlacement = Dock.Left;
		TabItemPreviewMouseDownCommand = new SimpleCommand(OnTabItemPreviewMouseDown);
		TabItemPreviewMouseUpCommand = new SimpleCommand(OnTabItemPreviewMouseUp);
		storyboard = new Storyboard();
		storyboard.Completed += (_, _) => Animate();
		Loaded += OnLoaded;
	}

	private void OnLoaded(object sender, RoutedEventArgs e) {
		if (contentPanel == null) {
			return;  // 模板尚未就绪：不做可见性处理，避免空引用
		}
		contentPanel.Visibility = SelectedIndex == -1 ? Visibility.Collapsed : Visibility.Visible;
	}

	public override void OnApplyTemplate() {
		base.OnApplyTemplate();
		// 用 as 取值并判空：模板子元素可能缺失，且 OnSelectionChanged/Animate 可能先于模板应用触发
		contentPanel = GetTemplateChild("ContentPanel") as Border;
		fluentBorder = GetTemplateChild("FluentBorder") as FluentBorder;
		if (fluentBorder != null) {
			Storyboard.SetTarget(storyboard, fluentBorder);
		}
		// v1.2.9 B4B-09：首次 OnSelectionChanged 可能早于模板应用——此时 Animate 因 fluentBorder 为 null
		// 提前返回但不清 targetIndex，此后所有切换都只走"仅更新值"分支，指示条动画永久停摆。
		// 模板就绪后若存在未消费的目标索引，补偿执行一次动画
		if (targetIndex != null) {
			Animate();
		}
	}

	private void OnTabItemPreviewMouseDown(object? args) {
		var e = (MouseButtonEventArgs)args!;
		mouseDownFileTabItem = (TabItem)ContainerFromElement((DependencyObject)e.OriginalSource)!;
		mouseDownPoint = e.GetPosition(this);
		e.Handled = true;
	}

	private void OnTabItemPreviewMouseUp(object? args) {
		var e = (MouseButtonEventArgs)args!;
		var tabItem = (TabItem?)ContainerFromElement((DependencyObject)e.OriginalSource);
		if (tabItem != null && tabItem == mouseDownFileTabItem) {
			var point = e.GetPosition(this);
			if (Math.Abs(point.X - mouseDownPoint.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - mouseDownPoint.Y) < SystemParameters.MinimumVerticalDragDistance) {
				if (!tabItem.IsSelected) {
					SelectedItem = tabItem;
					if (contentPanel != null) {
						contentPanel.Visibility = Visibility.Visible;
					}
				} else if (CanDeselect && !GetKeepSelectedOnRepeatClick(tabItem)) {
					// v1.2.11：被标记的 TabItem（侧边栏"桌面"）重复点击保持选中——
					// 取消选中会连带收起侧边栏，与"常驻选中态"的预期冲突
					SelectedIndex = -1;
					if (contentPanel != null) {
						contentPanel.Visibility = Visibility.Collapsed;
					}
				}
			}
		}
	}

	/// <summary>
	/// 指示条（FluentBorder）动画的几何常量。
	/// 与 FileTabControl 的模板样式强耦合（见 CustomControls.xaml）：
	/// 单行标签高 40（:83 ContentPresenter Height="40"）、指示条高 24（:120 FluentBorder Height="24"）、
	/// 行内垂直居中偏移 = (40-24)/2 = 8。改样式高度时必须同步修改这里，否则指示条错位
	/// </summary>
	private const double TabItemHeight = 40d;                      // 单行标签高度（TabItem 样式）
	private const double IndicatorHeight = 24d;                    // 指示条高度（FluentBorder 样式）
	private const double IndicatorTopOffset = (TabItemHeight - IndicatorHeight) / 2d;  // 行内居中偏移
	private const double CollapseTopShift = IndicatorTopOffset - TabItemHeight;        // 收起时越过首行上方一段，完全隐藏

	protected override void OnSelectionChanged(SelectionChangedEventArgs e) {
		base.OnSelectionChanged(e);
		// v0.4（侧栏「抽屉」）：内容面板可见性跟随选中态，统一在此同步 ——
		// 原实现只在 OnLoaded 与「鼠标点击」处理（OnTabItemPreviewMouseUp）里设 Visibility。
		// 抽屉收起后（SelectedIndex=-1 → ContentPanel 已 Collapsed），若选中由非鼠标路径程序化恢复
		// （如 TabItem 拖拽悬停 DragEnter 选中、UIA SelectionItemPattern.Select），列宽会恢复成 SidebarWidth
		// 但面板仍 Collapsed → 展开成一片 420/300px 空白。这里改为"有选中即 Visible、无选中即 Collapsed"，
		// 与列宽/配置的状态来源（MainWindow.OnSidebarSelectionChanged）保持一致。
		// 模板未就绪（contentPanel == null）时跳过：OnApplyTemplate 后的 Loaded 会补一次（见 OnLoaded）
		if (contentPanel != null) {
			contentPanel.Visibility = SelectedIndex == -1 ? Visibility.Collapsed : Visibility.Visible;
		}
		if (targetIndex == null) {
			targetIndex = SelectedIndex;
			Animate();
		} else {
			targetIndex = SelectedIndex;
		}
	}

	private void Animate() {
		if (targetIndex == null || fluentBorder == null) {
			return;  // 模板未就绪时不执行动画（避免空引用）
		}
		var index = targetIndex.Value;
		targetIndex = null;
		double toTop;
		var nowTop = fluentBorder.Margin.Top;
		if (index < 0) {
			var itemsCount = Items.Count;
			if (nowTop > itemsCount * (TabItemHeight / 2d)) {
				toTop = itemsCount * TabItemHeight + IndicatorTopOffset;
			} else {
				toTop = CollapseTopShift;
			}
		} else {
			toTop = index * TabItemHeight + IndicatorTopOffset;
		}
		var topAnimation = new DoubleAnimation(toTop, TimeSpan.FromMilliseconds(200)) { EasingFunction = CubicEase };
		Storyboard.SetTargetProperty(topAnimation, new PropertyPath(FluentBorder.TopProperty));
		var bottomAnimation = new DoubleAnimation(toTop + IndicatorHeight, TimeSpan.FromMilliseconds(200)) { EasingFunction = CubicEase };
		Storyboard.SetTargetProperty(bottomAnimation, new PropertyPath(FluentBorder.BottomProperty));
		if (nowTop > toTop) {
			bottomAnimation.BeginTime = TimeSpan.FromMilliseconds(100);
		} else {
			topAnimation.BeginTime = TimeSpan.FromMilliseconds(100);
		}
		storyboard.Children.Clear();
		storyboard.Children.Add(topAnimation);
		storyboard.Children.Add(bottomAnimation);
		storyboard.Begin(fluentBorder);
	}
}