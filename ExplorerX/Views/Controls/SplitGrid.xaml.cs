using System;
using System.Collections;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ExplorerX.Utils;
using ExplorerX.ViewModels;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 提供分屏支持
/// </summary>
public partial class SplitGrid : IEnumerable<FileTabControl> {
	public MainWindow MainWindow { get; }

	private SplitGrid? OwnerSplitGrid {
		set {
			if (ownerSplitGrid != value) {
				ownerSplitGrid = value;
				FileTabControl.UpdateTabContextMenu();
			}
		}
	}

	private SplitGrid? ownerSplitGrid;

	public FileTabControl FileTabControl { get; private set; }

	/// <summary>
	/// 是否有其他分屏
	/// </summary>
	public bool AnySplitScreen => ownerSplitGrid != null || otherSplitGrid != null;

	/// <summary>
	/// 分屏的阈值，即鼠标到边界占比多少时显示为边界分屏
	/// </summary>
	private const double Threshold = 0.3d;

	private static DoubleAnimation? showAnimation, hideAnimation;
	private SplitOrientation orientation;
	/// <summary>
	/// 如果分屏，会把FileTabControl放在这里面
	/// </summary>
	private SplitGrid? thisSplitGrid;
	/// <summary>
	/// 如果分屏，这个是分的另一个Grid
	/// </summary>
	private SplitGrid? otherSplitGrid;

	private bool isClosing;

	/// <summary>
	/// 是否为最右上的Grid，如果是，那么其中的TabControl要避免遮挡窗口的控制按钮
	/// </summary>
	private bool IsTopRightGrid {
		set {
			if (value) {
				FileTabControl.TabBorderRootMargin = new Thickness(0, 0, 130, 0);
			} else {
				FileTabControl.TabBorderRootMargin = new Thickness();
			}
			isTopRightGrid = value;
		}
	}

	private bool isTopRightGrid;

#if DEBUG
	private static int id;
#endif

	// 冻结的 Freezable：静态共享缓动函数不再有变更通知开销，且可安全跨线程/多实例共用
	// v1.4.7（F-028）：三处重复的 CreateFrozenCubicEase 已提取到 AnimationHelper
	private static readonly CubicEase CubicEase = AnimationHelper.CreateFrozenCubicEase();

	private SplitGrid(MainWindow mainWindow, SplitGrid? ownerSplitGrid) {
		FileTabControl = null!;
		showAnimation ??= new DoubleAnimation(0.5d, new Duration(TimeSpan.FromMilliseconds(100))) { EasingFunction = CubicEase };
		hideAnimation ??= new DoubleAnimation(0d, new Duration(TimeSpan.FromMilliseconds(100))) { EasingFunction = CubicEase };

		MainWindow = mainWindow;
		this.ownerSplitGrid = ownerSplitGrid;
		InitializeComponent();

#if DEBUG
		Name = $"SplitGrid{id++}";
#endif
	}

	public SplitGrid(MainWindow mainWindow, SplitGrid? ownerSplitGrid, FileTabViewModel? tab = null) : this(mainWindow, ownerSplitGrid) {
		FileTabControl = new FileTabControl(mainWindow, this, tab);
		Children.Insert(0, FileTabControl);
		FileTabControl.UpdateTabContextMenu();
		if (ownerSplitGrid == null) {
			IsTopRightGrid = true;
		}
	}

	public SplitGrid(MainWindow mainWindow, SplitGrid? ownerSplitGrid, FileTabControl tab) : this(mainWindow, ownerSplitGrid) {
		FileTabControl = tab;
		FileTabControl.OwnerSplitGrid = this;
		Children.Insert(0, tab);
		FileTabControl.UpdateTabContextMenu();
		if (ownerSplitGrid == null) {
			IsTopRightGrid = true;
		}
	}

	/// <summary>
	/// 将FileTabControl放入thisSplitGrid
	/// </summary>
	private void FirstSplit() {
		// 首次分屏，要把FileTabControl加入一个新的splitGrid里
		Children.Remove(FileTabControl);
		thisSplitGrid = new SplitGrid(MainWindow, this, FileTabControl);
		Children.Insert(0, thisSplitGrid);
		DragArea.AllowDrop = false;  // 取消分屏拖动
		DragArea.Background = null;
		Splitter.Visibility = Visibility.Visible;
	}

	/// <summary>
	/// 分屏，将一个TabItem加入
	/// </summary>
	/// <returns>是否成功</returns>
	public bool Split(FileTabViewModel tab, SplitOrientation orientation) {
		if (otherSplitGrid != null) {  // 已经分屏了，就直接返回
			return false;
		}

		var contains = FileTabControl.TabItems.Contains(tab);  // 要分屏的tab是否包含在了当前TabControl中
		if (orientation == SplitOrientation.None) {
			if (!contains) {
				FileTabControl.TabItems.Add(tab);
				FileTabControl.SelectedIndex = FileTabControl.TabItems.Count - 1;
				FileTabItem.DragTabDestination = FileTabControl;
			}
		} else if (!contains || FileTabControl.TabItems.Count > 1) {  // 要么不包含，要么TabControl中有超过一个Tab才分屏
			switch (orientation) {
			case SplitOrientation.Left: {  // tab不在当前TabControl中或者TabControl中有超过一个Tab
				ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1d) });  // Splitter
				Splitter.SetValue(ColumnProperty, 1);
				ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 100 });
				FirstSplit();
				thisSplitGrid?.SetValue(ColumnProperty, 2);
				otherSplitGrid = new SplitGrid(MainWindow, this, tab);
				otherSplitGrid.SetValue(ColumnProperty, 0);
				Children.Insert(0, otherSplitGrid);
				FileTabItem.DragTabDestination = FileTabControl;
				return true;
			}
			case SplitOrientation.Bottom: {
				RowDefinitions.Add(new RowDefinition { Height = new GridLength(1d) });
				Splitter.SetValue(RowProperty, 1);
				RowDefinitions.Add(new RowDefinition { MinHeight = 100 });
				FirstSplit();
				otherSplitGrid = new SplitGrid(MainWindow, this, tab);
				otherSplitGrid.SetValue(RowProperty, 2);
				Children.Insert(0, otherSplitGrid);
				FileTabItem.DragTabDestination = FileTabControl;
				return true;
			}
			case SplitOrientation.Right: {
				ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1d) });  // Splitter
				Splitter.SetValue(ColumnProperty, 1);
				ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 100 });
				FirstSplit();
				otherSplitGrid = new SplitGrid(MainWindow, this, tab);
				if (isTopRightGrid) {
					otherSplitGrid.IsTopRightGrid = true;
					IsTopRightGrid = false;
					// 注意：这里不要再直接改 FileTabControl.TabBorderRoot.Margin——
					// 那会给模板子元素写入本地值，覆盖其 Margin="{TemplateBinding TabBorderRootMargin}"，
					// 导致此后 IsTopRightGrid=true 时（需右留 130 避让窗口按钮）不再生效。
					// IsTopRightGrid=false 的 setter 已把 TabBorderRootMargin 复位为默认值。
				}
				otherSplitGrid.SetValue(ColumnProperty, 2);
				Children.Insert(0, otherSplitGrid);
				FileTabItem.DragTabDestination = FileTabControl;
				return true;
			}
			}
		}
		return false;
	}

	/// <summary>
	/// 关闭这个Grid和他的所有子Grid
	/// </summary>
	/// <returns></returns>
	public void Close() {
		if (isClosing) {
			return;
		}
		isClosing = true;
		FileTabControl.Close();
		thisSplitGrid = null;
		otherSplitGrid?.Close();
		otherSplitGrid = null;
		if (ownerSplitGrid != null) {
			if (ownerSplitGrid.thisSplitGrid == this) {
				ownerSplitGrid.CancelSplit();
			} else {
				ownerSplitGrid.CancelSubSplit();
			}
		}
	}

	/// <summary>
	/// v1.2.9 B4B-16：取消分屏操作的重入保护标志。
	/// CancelSplit/CancelSubSplit 内部会 Close 子 Grid，Close 又会沿 owner 链回调回本对象；
	/// 与外部流程交错时半完成状态下重入会读到已置空的 thisSplitGrid/otherSplitGrid 并 NRE
	/// （当前调用点不可达，属实健壮性加固）
	/// </summary>
	private bool isCancelling;

	/// <summary>
	/// 关闭当前的分屏。比如说分屏了一次是在右边，那么就关闭左边的分屏，让右半边充满。下面的注释都假设是向右分屏。
	/// </summary>
	public void CancelSplit() {
		if (isCancelling) {
			return;  // v1.2.9 B4B-16：重入保护，见 isCancelling 注释
		}
		isCancelling = true;
		try {
			if (thisSplitGrid != null && otherSplitGrid != null) {  // 如果右半边有分屏，否则就是没有分屏的状态，直接关闭
				otherSplitGrid.IsTopRightGrid = isTopRightGrid;
				otherSplitGrid.OwnerSplitGrid = null;
				thisSplitGrid.Close();
				Children.RemoveRange(0, 2);  // index0和1分别是FileTabControl的SplitGrid和otherSplitGrid，2是分屏的预览Grid，不能Remove
				FileTabControl = otherSplitGrid.FileTabControl;  // 换成otherSplitGrid.FileTabControl
				FileTabControl.OwnerSplitGrid = this;
				otherSplitGrid.MoveChildren(this);
				FileTabControl.UpdateTabContextMenu();
			} else {
				Close();
			}
		} finally {
			isCancelling = false;  // 操作完成后本 Grid 仍在使用（存活方），复位以便后续正常调用
		}
	}

	/// <summary>
	/// 关闭子分屏
	/// </summary>
	public void CancelSubSplit() {
		if (isCancelling) {
			return;  // v1.2.9 B4B-16：重入保护，见 isCancelling 注释
		}
		isCancelling = true;
		try {
			if (thisSplitGrid != null && otherSplitGrid != null) {
				IsTopRightGrid = otherSplitGrid.isTopRightGrid;
				otherSplitGrid.Close();
				Children.RemoveRange(0, 2);
				thisSplitGrid.MoveChildren(this);
				FileTabControl.UpdateTabContextMenu();
			}
		} finally {
			isCancelling = false;
		}
	}

	/// <summary>
	/// 将Children和分屏状况移动到另一个splitGrid中，要保证splitGrid的Children是空的，之后这个SplitGrid就没用了
	/// </summary>
	/// <param name="splitGrid"></param>
	private void MoveChildren(SplitGrid splitGrid) {
#if DEBUG
		Name = "Deleted" + Name;
#endif
		if (thisSplitGrid != null && otherSplitGrid != null) {  // 说明自己分屏了
			Children.RemoveRange(0, 2);  // 那就需要Remove两个SplitGrid
										 // 下面需要将Column和Row定义设置成一样的
			if (splitGrid.ColumnDefinitions.Count < ColumnDefinitions.Count) {
				splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1d) });
				splitGrid.Splitter.SetValue(ColumnProperty, 1);
				splitGrid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 100 });
			} else if (splitGrid.ColumnDefinitions.Count > ColumnDefinitions.Count) {
				splitGrid.ColumnDefinitions.RemoveRange(1, 2);
			}
			if (splitGrid.RowDefinitions.Count < RowDefinitions.Count) {
				splitGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1d) });
				splitGrid.Splitter.SetValue(RowProperty, 1);
				splitGrid.RowDefinitions.Add(new RowDefinition { MinHeight = 100 });
			} else if (splitGrid.RowDefinitions.Count > RowDefinitions.Count) {
				splitGrid.RowDefinitions.RemoveRange(1, 2);
			}
			splitGrid.Children.Insert(0, thisSplitGrid);
			splitGrid.thisSplitGrid = thisSplitGrid;
			thisSplitGrid.OwnerSplitGrid = splitGrid;
			splitGrid.Children.Insert(0, otherSplitGrid);
			splitGrid.otherSplitGrid = otherSplitGrid;
			otherSplitGrid.OwnerSplitGrid = splitGrid;
		} else {
			Children.RemoveAt(0);  // 把child0移除，即FileTabControl
			splitGrid.Children.Insert(0, FileTabControl);  // 把FileTabControl加入child0，因为没有分屏，所以FileTabControl不用套SplitGrid
			FileTabControl.OwnerSplitGrid = splitGrid;
			splitGrid.thisSplitGrid = splitGrid.otherSplitGrid = null;
			splitGrid.Splitter.Visibility = Visibility.Collapsed;
			if (splitGrid.ColumnDefinitions.Count == 3) {
				splitGrid.ColumnDefinitions.RemoveRange(1, 2);
			}
			if (splitGrid.RowDefinitions.Count == 3) {
				splitGrid.RowDefinitions.RemoveRange(1, 2);
			}
			splitGrid.DragArea.AllowDrop = true;
			splitGrid.DragArea.Background = Brushes.Transparent;
		}
		FileTabControl.UpdateTabContextMenu();
	}

	protected override void OnMouseMove(MouseEventArgs e) {
		base.OnMouseMove(e);
		if (FileTabItem.DraggingFileTab != null && !DragArea.IsHitTestVisible) {  // 正在拖动标签页
			DragArea.IsHitTestVisible = true;
			SplitPreviewRectangle.BeginAnimation(OpacityProperty, showAnimation);
			FileTabItem.DragEnd += OnDragEnd;
		}
	}

	protected void DragArea_OnMouseLeave(object s, MouseEventArgs e) {
		if (FileTabItem.DraggingFileTab != null) {
			FileTabItem.DragEnd -= OnDragEnd;
			HidePreview();
		}
	}

	private void OnDragEnd() {
		// v1.2.9 B4B-08：先退订自身——DragEnd 是静态广播（一次拖拽会通知所有订阅过的 Grid），
		// 原实现只在 MouseLeave 退订，拖拽结束退订缺失会留下过期订阅
		FileTabItem.DragEnd -= OnDragEnd;
		// v1.2.9 B4B-08：校验本次拖拽的真实目标（读码设计：以"鼠标所在的最内层分屏"为准）。
		// 拖拽途中经过/嵌套的多个 Grid 都会订阅 DragEnd，不校验会全部执行 Split 造成多重分屏
		// （已分屏 L/R 场景：跨屏拖拽导致 L 与外层 Grid 都被额外分屏）。
		// ① 鼠标必须停在本 Grid 的拖放区域内（DragArea.IsHitTestVisible 仅在鼠标处于本 Grid 期间置位，
		//    DragArea_OnMouseLeave 复位）——排除途经订阅与已离开的 Grid
		if (!DragArea.IsHitTestVisible) {
			return;
		}
		// ② 若鼠标位于本 Grid 的子分屏内，则目标是最内层的子 Grid（它同样订阅了 DragEnd），本 Grid 不参与；
		//    ③ 鼠标不在本 Grid 内（坐标越界）同样不参与
		if (IsPointInside(thisSplitGrid) || IsPointInside(otherSplitGrid) || !IsPointInside(this)) {
			return;
		}
		HidePreview();
		if (FileTabItem.DraggingFileTab != null) {
			Split((FileTabViewModel)FileTabItem.DraggingFileTab.DataContext, orientation);
		}
	}

	/// <summary>
	/// v1.2.9 B4B-08：鼠标当前是否位于指定 Grid 的区域内（未分屏/未布局时返回 false）。
	/// 用 Mouse.GetPosition 而非 IsMouseOver：拖拽期间鼠标被捕获、命中目标可能被分屏覆盖层切换，
	/// 命中测试状态不可靠；坐标查询不受事件路由影响
	/// </summary>
	private static bool IsPointInside(SplitGrid? grid) {
		if (grid == null || grid.ActualWidth <= 0 || grid.ActualHeight <= 0) {
			return false;
		}
		var p = Mouse.GetPosition(grid);
		return p.X >= 0 && p.Y >= 0 && p.X < grid.ActualWidth && p.Y < grid.ActualHeight;
	}

	private void HidePreview() {
		SplitPreviewRectangle.BeginAnimation(OpacityProperty, hideAnimation);
		DragArea.IsHitTestVisible = false;
	}

	protected void DragArea_OnMouseMove(object s, MouseEventArgs e) {
		if (FileTabItem.DraggingFileTab != null) {
			var p = e.GetPosition(this);
			var width = ActualWidth;
			var height = ActualHeight;
			if (p.X < width * Threshold) {
				if (orientation != SplitOrientation.Left) {
					var animation = new ThicknessAnimation(new Thickness(0, 0, width * 0.5d, 0), new Duration(TimeSpan.FromMilliseconds(100))) { EasingFunction = CubicEase };
					SplitPreviewRectangle.BeginAnimation(MarginProperty, animation);
					orientation = SplitOrientation.Left;
				}
			} else if (p.Y > height * (1 - Threshold)) {
				if (orientation != SplitOrientation.Bottom) {
					var animation = new ThicknessAnimation(new Thickness(0, height * 0.5d, 0, 0), new Duration(TimeSpan.FromMilliseconds(100))) { EasingFunction = CubicEase };
					SplitPreviewRectangle.BeginAnimation(MarginProperty, animation);
					orientation = SplitOrientation.Bottom;
				}
			} else if (p.X > width * (1 - Threshold)) {
				if (orientation != SplitOrientation.Right) {
					var animation = new ThicknessAnimation(new Thickness(width * 0.5d, 0, 0, 0), new Duration(TimeSpan.FromMilliseconds(100))) { EasingFunction = CubicEase };
					SplitPreviewRectangle.BeginAnimation(MarginProperty, animation);
					orientation = SplitOrientation.Right;
				}
			} else if (orientation != SplitOrientation.None) {
				var animation = new ThicknessAnimation(new Thickness(), new Duration(TimeSpan.FromMilliseconds(100))) { EasingFunction = CubicEase };
				SplitPreviewRectangle.BeginAnimation(MarginProperty, animation);
				orientation = SplitOrientation.None;
			}
		}
	}

	public IEnumerator<FileTabControl> GetEnumerator() {
		var splitGrids = new Stack<SplitGrid>();
		splitGrids.Push(this);

		while (splitGrids.Count > 0) {
			var splitGrid = splitGrids.Pop();
			if (splitGrid.thisSplitGrid == null) { // 没有分屏，
				yield return splitGrid.FileTabControl;
			} else if (splitGrid.otherSplitGrid != null) {
				if (splitGrid.otherSplitGrid.thisSplitGrid != null) {  // 分的两个屏都也分屏了
					splitGrids.Push(splitGrid.thisSplitGrid);
					splitGrids.Push(splitGrid.otherSplitGrid);  // 入栈，继续遍历
				} else {
					splitGrids.Push(splitGrid.thisSplitGrid);
					yield return splitGrid.otherSplitGrid.FileTabControl;
				}
			}
		}
	}

	public override string ToString() {
		return Name;
	}

	IEnumerator IEnumerable.GetEnumerator() {
		return GetEnumerator();
	}
}
