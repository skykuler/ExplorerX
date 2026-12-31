using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ExplorerX.Views.Controls; 

public class FileTabPanel : Panel {
	public static readonly DependencyPropertyKey FluidMoveDurationPropertyKey =
		DependencyProperty.RegisterReadOnly("FluidMoveDuration", typeof(Duration), typeof(FileTabPanel),
			new PropertyMetadata(new Duration(TimeSpan.Zero)));

	/// <summary>
	///     流式行为持续时间
	/// </summary>
	public static readonly DependencyProperty FluidMoveDurationProperty =
		FluidMoveDurationPropertyKey.DependencyProperty;

	/// <summary>
	///     标签宽度
	/// </summary>
	public static readonly DependencyProperty TabItemWidthProperty = DependencyProperty.Register(
		nameof(TabItemWidth), typeof(double), typeof(FileTabPanel), new PropertyMetadata(200.0));

	/// <summary>
	///     标签高度
	/// </summary>
	public static readonly DependencyProperty TabItemHeightProperty = DependencyProperty.Register(
		nameof(TabItemHeight), typeof(double), typeof(FileTabPanel), new PropertyMetadata(30.0));

	/// <summary>
	///     是否已经加载
	/// </summary>
	private bool isLoaded;

	private Size oldSize;

	/// <summary>
	///     选项卡字典
	/// </summary>
	internal readonly Dictionary<int, FileTabItem> ItemDict = new();

	public FileTabPanel() {
		Loaded += (_, _) => {
			if (isLoaded) {
				return;
			}
			Measure(new Size(DesiredSize.Width, ActualHeight));
			foreach (var item in ItemDict.Values) {
				item.FileTabPanel = this;
			}
			isLoaded = true;
		};
	}

	/// <summary>
	///     流式行为持续时间
	/// </summary>
	public Duration FluidMoveDuration {
		get => (Duration)GetValue(FluidMoveDurationProperty);
		set => SetValue(FluidMoveDurationProperty, value);
	}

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

	/// <summary>
	/// 存储之前的，当鼠标在上面的时候，就不自动把标签页宽度调大，方便连续关闭
	/// </summary>
	private double prevActualItemWidth = double.PositiveInfinity;

	private bool isWaitingForMouseLeave;

	/// <summary>
	/// 固定标签宽度相对普通标签的比例（固定标签为普通标签的一半长度）
	/// </summary>
	public const double PinnedWidthRatio = 0.5d;

	/// <summary>
	/// 固定标签宽度下限（避免普通标签宽度被设置得过小时固定标签不可用）
	/// </summary>
	public const double MinPinnedTabWidth = 60d;

	/// <summary>
	/// 普通标签压缩后的宽度下限。
	/// 必须为正数：宽度会传给 <see cref="Rect"/>（显式拒绝负值，抛 ArgumentException），
	/// 而本类在 ArrangeOverride 热路径中，异常会导致进程终止。
	/// 取 36px：仍能容纳图标与 1–2 个字符，且保证标签条不出现负宽度
	/// </summary>
	public const double MinNormalTabWidth = 36d;

	private static bool IsPinnedChild(UIElement child) {
		return child is FileTabItem { DataContext: ViewModels.FileTabViewModel { IsPinned: true } };
	}

	protected override Size MeasureOverride(Size constraint) {
		if (TemplatedParent is not FileTabControl tabControl) {
			return oldSize;
		}
		constraint.Height = TabItemHeight;

		var size = new Size();

		ItemDict.Clear();

		var count = InternalChildren.Count;
		if (count == 0) {
			oldSize = new Size();
			return oldSize;
		}
		constraint.Width += InternalChildren.Count;

		// 固定标签使用窄条固定宽度，其余标签均分剩余空间
		var pinnedCount = 0;
		for (var index = 0; index < count; index++) {
			if (IsPinnedChild(InternalChildren[index])) {
				pinnedCount++;
			}
		}
		var normalCount = count - pinnedCount;

		var itemWidth = TabItemWidth;
		var containerWidth = tabControl.TabBorder.ActualWidth;
		var newButtonLeft = 0d;
		// 固定标签宽度：普通标签长度的一半（用户指定），并设下限避免过窄
		var pinnedWidth = Math.Max(TabItemWidth * PinnedWidthRatio, MinPinnedTabWidth);
		if (normalCount > 0) {
			var available = containerWidth > 0 ? containerWidth - pinnedCount * pinnedWidth : itemWidth * normalCount;
			var fitWidth = available / normalCount;
			if (fitWidth < itemWidth) {
				// 空间不足时压缩普通标签。
				// 必须钳到正数：当"固定标签宽度之和 > 标签栏宽度"时 available 为负，
				// fitWidth 随之变负，itemWidth 会变成负数并传到下面 new Rect { Width = width }——
				// WPF 的 Rect 显式拒绝负宽度并抛 ArgumentException，
				// 而这里是 ArrangeOverride 内部（布局热路径），异常会直接终止进程。
				// 触发场景很常见：窗口变窄 + 固定了几个标签
				// v1.4.0：**向下取整到整数像素** —— 这是"标签栏文字发虚"的根因修复。
				// fitWidth 是 available / normalCount 的浮点商（如 203.333），使每个标签的排列
				// 起点落在半像素坐标上，WPF 随之启用亚像素抗锯齿，文字看起来发虚。
				// 本机 100% DPI（96dpi）下尤其明显；文件列表没有该问题，是因为那边一直开着
				// UseLayoutRounding——仅在子元素上取整不够，父容器给出的起点偏移本身也必须是整数。
				itemWidth = Math.Max(Math.Floor(fitWidth), MinNormalTabWidth);
			}
		}
		// -1 为标签项之间的边框/间隔补偿（Arrangement 时每个标签占 itemWidth，
		// 内部实际可用宽度需减去自身 BorderThickness）；下限钳到 1 保证不会出现 0 或负宽度
		var actualItemWidth = Math.Max(itemWidth - 1, 1);
		if (actualItemWidth > prevActualItemWidth) {
			// 标签页变大了，说明关闭了，这个时候就看鼠标指针是不是在上面悬浮着
			if (IsMouseOver) {
				actualItemWidth = prevActualItemWidth;  // 就先不变大，保留
				itemWidth = actualItemWidth + 1;
				isWaitingForMouseLeave = true;
			} else {
				prevActualItemWidth = actualItemWidth;
			}
		} else {
			prevActualItemWidth = actualItemWidth;
		}

		for (var index = 0; index < count; index++) {
			if (InternalChildren[index] is FileTabItem tabItem) {
				var isPinned = IsPinnedChild(tabItem);
				var width = isPinned ? pinnedWidth : itemWidth;
				// 复用已有的平移变换并复位偏移：
				// 原实现每次测量都新建 TranslateTransform（标签频繁布局/滚动时产生大量短命对象，
				// 加重 GC 压力）；Arrange 已给出新位置，只需把残留偏移归零
				if (tabItem.RenderTransform is TranslateTransform transform) {
					if (transform.X != 0d) {
						transform.X = 0d;
					}
					if (transform.Y != 0d) {
						transform.Y = 0d;
					}
				} else {
					tabItem.RenderTransform = new TranslateTransform();
				}
				tabItem.MaxWidth = width;
				var rect = new Rect {
					X = size.Width - tabItem.BorderThickness.Left,
					Width = width,
					Height = TabItemHeight
				};
				newButtonLeft = Math.Max(newButtonLeft, rect.X + width);
				tabItem.Arrange(rect);
				tabItem.ItemWidth = isPinned ? pinnedWidth - 1 : actualItemWidth;
				tabItem.CurrentIndex = index;
				tabItem.TargetOffsetX = 0;
				ItemDict[index] = tabItem;
				size.Width += width;
			}
		}
		tabControl.NewTabButton.Margin = new Thickness(newButtonLeft + 12, 5, 0, 3);

		size.Height = constraint.Height;
		oldSize = size;
		return oldSize;
	}

	protected override void OnMouseLeave(MouseEventArgs e) {
		base.OnMouseLeave(e);
		if (isWaitingForMouseLeave) {
			isWaitingForMouseLeave = false;
			prevActualItemWidth = double.PositiveInfinity;
			Measure(new Size(DesiredSize.Width, ActualHeight));
		}
	}
}