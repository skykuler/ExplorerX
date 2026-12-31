using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ExplorerX.Views.Controls; 

/// <summary>
///     A implementation of a wrap panel that supports virtualization and can be used in horizontal and vertical
///     orientation.
///     <p class="note">In order to work properly all items must have the same size.</p>
/// </summary>
public class VirtualizingWrapPanel : VirtualizingPanelBase {
	public static readonly DependencyProperty SpacingModeProperty = DependencyProperty.Register(nameof(SpacingMode), typeof(SpacingMode), typeof(VirtualizingWrapPanel), new FrameworkPropertyMetadata(SpacingMode.Uniform, FrameworkPropertyMetadataOptions.AffectsMeasure));

	public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(VirtualizingWrapPanel), new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure, (obj, _) => ((VirtualizingWrapPanel)obj).Orientation_Changed()));

	public static readonly DependencyProperty ItemSizeProperty = DependencyProperty.Register(nameof(ItemSize), typeof(Size), typeof(VirtualizingWrapPanel), new FrameworkPropertyMetadata(Size.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure));

	public static readonly DependencyProperty StretchItemsProperty = DependencyProperty.Register(nameof(StretchItems), typeof(bool), typeof(VirtualizingWrapPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsArrange));

	protected Size childSize;

	protected int itemsPerRowCount;

	protected int rowCount;

	/// <summary>
	///     Gets or sets the spacing mode used when arranging the items. The default value is
	///     <see cref="SpacingMode.Uniform" />.
	/// </summary>
	public SpacingMode SpacingMode {
		get => (SpacingMode)GetValue(SpacingModeProperty);
		set => SetValue(SpacingModeProperty, value);
	}

	/// <summary>
	///     Gets or sets a value that specifies the orientation in which items are arranged. The default value is
	///     <see cref="Orientation.Vertical" />.
	/// </summary>
	public Orientation Orientation {
		get => (Orientation)GetValue(OrientationProperty);
		set => SetValue(OrientationProperty, value);
	}

	/// <summary>
	///     Gets or sets a value that specifies the size of the items. The default value is <see cref="Size.Empty" />.
	///     If the value is <see cref="Size.Empty" /> the size of the items got measured by the first realized item.
	/// </summary>
	public Size ItemSize {
		get => (Size)GetValue(ItemSizeProperty);
		set => SetValue(ItemSizeProperty, value);
	}

	public bool IsGroupPanel { get; set; }

	/// <summary>
	///     Gets or sets a value that specifies if the items get stretched to fill up remaining space. The default value is
	///     false.
	/// </summary>
	/// <remarks>
	///     The MaxWidth and MaxHeight properties of the ItemContainerStyle can be used to limit the stretching.
	///     In this case the use of the remaining space will be determined by the SpacingMode property.
	/// </remarks>
	public bool StretchItems {
		get => (bool)GetValue(StretchItemsProperty);
		set => SetValue(StretchItemsProperty, value);
	}

	private void Orientation_Changed() {
		MouseWheelScrollDirection = Orientation == Orientation.Vertical ? ScrollDirection.Vertical : ScrollDirection.Horizontal;
	}

	protected override Size MeasureOverride(Size availableSize) {
		UpdateChildSize(availableSize);
		return base.MeasureOverride(availableSize);
	}

	private void UpdateChildSize(Size availableSize) {
		if (ItemsOwner is IHierarchicalVirtualizationAndScrollInfo groupItem
		    && GetIsVirtualizingWhenGrouping(ItemsControl)) {
			if (Orientation == Orientation.Vertical) {
				availableSize.Width = groupItem.Constraints.Viewport.Size.Width;
				availableSize.Width = Math.Max(availableSize.Width - (Margin.Left + Margin.Right), 0);
			} else {
				availableSize.Height = groupItem.Constraints.Viewport.Size.Height;
				availableSize.Height = Math.Max(availableSize.Height - (Margin.Top + Margin.Bottom), 0);
			}
		}

		var itemSize = ItemSize;
		if (itemSize != Size.Empty) {
			childSize = itemSize;
		} else if (InternalChildren.Count != 0) {
			childSize = InternalChildren[0].DesiredSize;
		} else {
			childSize = CalculateChildSize();
		}

		if (double.IsInfinity(GetWidth(availableSize))) {
			itemsPerRowCount = Items.Count;
		} else {
			itemsPerRowCount = Math.Max(1, (int)Math.Floor(GetWidth(availableSize) / GetWidth(childSize)));
		}

		rowCount = (int)Math.Ceiling((double)Items.Count / itemsPerRowCount);
	}

	private Size CalculateChildSize() {
		if (Items.Count == 0) {
			return new Size(0, 0);
		}
		var startPosition = ItemContainerGenerator.GeneratorPositionFromIndex(0);
		using (ItemContainerGenerator.StartAt(startPosition, GeneratorDirection.Forward, true)) {
			var child = (UIElement?)ItemContainerGenerator.GenerateNext();
			if (child == null) {
				return new Size(0, 0);
			}
			AddInternalChild(child);
			ItemContainerGenerator.PrepareItemContainer(child);
			child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return child.DesiredSize;
		}
	}

	protected override Size CalculateExtent(Size availableSize) {
		var extentWidth = SpacingMode != SpacingMode.None && !double.IsInfinity(GetWidth(availableSize))
			? GetWidth(availableSize)
			: GetWidth(childSize) * itemsPerRowCount;

		if (ItemsOwner is IHierarchicalVirtualizationAndScrollInfo groupItem) {
			if (Orientation == Orientation.Vertical) {
				extentWidth = Math.Max(extentWidth - (Margin.Left + Margin.Right), 0);
			} else {
				extentWidth = Math.Max(extentWidth - (Margin.Top + Margin.Bottom), 0);
			}
		}

		var extentHeight = GetHeight(childSize) * rowCount;
		return CreateSize(extentWidth, extentHeight);
	}

	protected void CalculateSpacing(Size finalSize, out double innerSpacing, out double outerSpacing) {
		var childSize = CalculateChildArrangeSize(finalSize);

		var finalWidth = GetWidth(finalSize);

		var totalItemsWidth = Math.Min(GetWidth(childSize) * itemsPerRowCount, finalWidth);
		var unusedWidth = finalWidth - totalItemsWidth;

		switch (SpacingMode) {
		case SpacingMode.Uniform:
			innerSpacing = outerSpacing = unusedWidth / (itemsPerRowCount + 1);
			break;

		case SpacingMode.BetweenItemsOnly:
			innerSpacing = unusedWidth / Math.Max(itemsPerRowCount - 1, 1);
			outerSpacing = 0;
			break;

		case SpacingMode.StartAndEndOnly:
			innerSpacing = 0;
			outerSpacing = unusedWidth / 2;
			break;

		case SpacingMode.None:
		default:
			innerSpacing = 0;
			outerSpacing = 0;
			break;
		}
	}

	protected override Size ArrangeOverride(Size finalSize) {
		var offsetX = GetX(Offset);
		var offsetY = GetY(Offset);

		/* When the items owner is a group item offset is handled by the parent panel. */
		if (ItemsOwner is IHierarchicalVirtualizationAndScrollInfo groupItem) {
			offsetY = 0;
		}

		var useGroupingArrange = IsGroupPanel && ItemsControl.IsGrouping;

		var childSize = Size.Empty;
		if (!useGroupingArrange) {
			childSize = CalculateChildArrangeSize(finalSize);
		}
		
		CalculateSpacing(finalSize, out var innerSpacing, out var outerSpacing);

		for (var childIndex = 0; childIndex < InternalChildren.Count; childIndex++) {
			var child = InternalChildren[childIndex];

			var itemIndex = GetItemIndexFromChildIndex(childIndex);

			var columnIndex = itemIndex % itemsPerRowCount;
			var rowIndex = itemIndex / itemsPerRowCount;

			if (useGroupingArrange) {
				childSize = child.DesiredSize;
			}

			var x = outerSpacing + columnIndex * (GetWidth(childSize) + innerSpacing);
			var y = rowIndex * GetHeight(childSize);

			if (GetHeight(finalSize) == 0.0) {
				/* When the parent panel is grouping and a cached group item is not 
				 * in the viewport it has no valid arrangement. That means that the 
				 * height/width is 0. Therefore the items should not be visible so 
				 * that they are not falsely displayed. */
				child.Arrange(new Rect(0, 0, 0, 0));
			} else {
				child.Arrange(CreateRect(x - offsetX, y - offsetY, childSize.Width, childSize.Height));
			}
		}

		return finalSize;
	}

	private Size CalculateChildArrangeSize(Size finalSize) {
		if (StretchItems) {
			if (Orientation == Orientation.Vertical) {
				var childMaxWidth = ReadMaxSizeFromStyle(true);
				var maxPossibleChildWith = finalSize.Width / itemsPerRowCount;
				var childWidth = Math.Min(maxPossibleChildWith, childMaxWidth);
				return new Size(childWidth, childSize.Height);
			}
			var childMaxHeight = ReadMaxSizeFromStyle(false);
			var maxPossibleChildHeight = finalSize.Height / itemsPerRowCount;
			var childHeight = Math.Min(maxPossibleChildHeight, childMaxHeight);
			return new Size(childSize.Width, childHeight);
		}
		return childSize;
	}

	// --- ItemContainerStyle 中 MaxWidth/MaxHeight 的读取缓存 ---
	// 原实现每次布局（Measure/Arrange 每帧多次）都遍历 ItemContainerStyle.Setters 找目标 Setter，
	// 属热路径上的 LINQ 枚举 + 逐项比较。Style 在运行时极少变化，故做缓存
	private Style? styleForSizeCache;
	private double cachedMaxWidth = double.PositiveInfinity;
	private double cachedMaxHeight = double.PositiveInfinity;

	/// <summary>
	/// 读取 ItemContainerStyle 中 MaxWidth（<paramref name="width"/> = true）或 MaxHeight 的值；
	/// 未设置时返回 PositiveInfinity。
	/// v1.2.9 B4B-20：原实现仅按 Style 引用缓存，Setter 被原地修改（如运行时改 Style.Setters 中
	/// 某个 Setter 的 Value）时不会失效，读到过期值。改为：只有已密封（IsSealed）的 Style 才可缓存——
	/// Style 一旦密封便不可再修改，引用相同即可放心命中；未密封的 Style 每次重新读取，保证正确性
	/// </summary>
	private double ReadMaxSizeFromStyle(bool width) {
		var style = ItemsControl.ItemContainerStyle;
		if (style != null && style.IsSealed && ReferenceEquals(style, styleForSizeCache)) {
			return width ? cachedMaxWidth : cachedMaxHeight;
		}
		var maxWidth = ReadItemContainerStyle(MaxWidthProperty, double.PositiveInfinity);
		var maxHeight = ReadItemContainerStyle(MaxHeightProperty, double.PositiveInfinity);
		if (style is { IsSealed: true }) {
			styleForSizeCache = style;
			cachedMaxWidth = maxWidth;
			cachedMaxHeight = maxHeight;
		} else {
			styleForSizeCache = null;  // 未密封的 Style 可能被修改：不进缓存
		}
		return width ? maxWidth : maxHeight;
	}

	private T ReadItemContainerStyle<T>(DependencyProperty property, T fallbackValue) where T : notnull {
		var value = ItemsControl.ItemContainerStyle?.Setters.OfType<Setter>()
			.FirstOrDefault(setter => setter.Property == property)?.Value;
		return (T)(value ?? fallbackValue);
	}

	protected override ItemRange UpdateItemRange() {
		if (!IsVirtualizing) {
			return new ItemRange(0, Items.Count - 1);
		}

		int startIndex;
		int endIndex;

		if (ItemsOwner is IHierarchicalVirtualizationAndScrollInfo groupItem) {
			if (!GetIsVirtualizingWhenGrouping(ItemsControl)) {
				return new ItemRange(0, Items.Count - 1);
			}

			var offset = new Point(Offset.X, groupItem.Constraints.Viewport.Location.Y);

			int offsetRowIndex;
			double offsetInPixel;

			if (ScrollUnit == ScrollUnit.Item) {
				offsetRowIndex = GetY(offset) >= 1 ? (int)GetY(offset) - 1 : 0; // ignore header
				offsetInPixel = offsetRowIndex * GetHeight(childSize);
			} else {
				offsetInPixel = Math.Min(Math.Max(GetY(offset) - GetHeight(groupItem.HeaderDesiredSizes.PixelSize), 0), GetHeight(Extent));
				offsetRowIndex = GetRowIndex(offsetInPixel);
			}

			var viewportHeight = Math.Min(GetHeight(Viewport), Math.Max(GetHeight(Extent) - offsetInPixel, 0));

			var rowCountInViewport = (int)Math.Ceiling((offsetInPixel + viewportHeight) / GetHeight(childSize)) - (int)Math.Floor(offsetInPixel / GetHeight(childSize));

			startIndex = offsetRowIndex * itemsPerRowCount;
			endIndex = Math.Min((offsetRowIndex + rowCountInViewport) * itemsPerRowCount - 1, Items.Count - 1);

			switch (CacheLengthUnit) {
			case VirtualizationCacheLengthUnit.Pixel: {
				var cacheBeforeInPixel = Math.Min(CacheLength.CacheBeforeViewport, offsetInPixel);
				var cacheAfterInPixel = Math.Min(CacheLength.CacheAfterViewport, GetHeight(Extent) - viewportHeight - offsetInPixel);
				var rowCountInCacheBefore = (int)(cacheBeforeInPixel / GetHeight(childSize));
				var rowCountInCacheAfter = (int)Math.Ceiling((offsetInPixel + viewportHeight + cacheAfterInPixel) / GetHeight(childSize)) - (int)Math.Ceiling((offsetInPixel + viewportHeight) / GetHeight(childSize));
				startIndex = Math.Max(startIndex - rowCountInCacheBefore * itemsPerRowCount, 0);
				endIndex = Math.Min(endIndex + rowCountInCacheAfter * itemsPerRowCount, Items.Count - 1);
				break;
			}
			case VirtualizationCacheLengthUnit.Item:
				startIndex = Math.Max(startIndex - (int)CacheLength.CacheBeforeViewport, 0);
				endIndex = Math.Min(endIndex + (int)CacheLength.CacheAfterViewport, Items.Count - 1);
				break;
			}
		} else {
			var viewportStartPos = GetY(Offset);
			var viewportEndPos = GetY(Offset) + GetHeight(Viewport);

			if (CacheLengthUnit == VirtualizationCacheLengthUnit.Pixel) {
				viewportStartPos = Math.Max(viewportStartPos - CacheLength.CacheBeforeViewport, 0);
				viewportEndPos = Math.Min(viewportEndPos + CacheLength.CacheAfterViewport, GetHeight(Extent));
			}

			var startRowIndex = GetRowIndex(viewportStartPos);
			startIndex = startRowIndex * itemsPerRowCount;

			var endRowIndex = GetRowIndex(viewportEndPos);
			endIndex = Math.Min(endRowIndex * itemsPerRowCount + (itemsPerRowCount - 1), Items.Count - 1);

			switch (CacheLengthUnit) {
			case VirtualizationCacheLengthUnit.Page: {
				var itemsPerPage = endIndex - startIndex + 1;
				startIndex = Math.Max(startIndex - (int)CacheLength.CacheBeforeViewport * itemsPerPage, 0);
				endIndex = Math.Min(endIndex + (int)CacheLength.CacheAfterViewport * itemsPerPage, Items.Count - 1);
				break;
			}
			case VirtualizationCacheLengthUnit.Item:
				startIndex = Math.Max(startIndex - (int)CacheLength.CacheBeforeViewport, 0);
				endIndex = Math.Min(endIndex + (int)CacheLength.CacheAfterViewport, Items.Count - 1);
				break;
			}
		}

		return new ItemRange(startIndex, endIndex);
	}

	private int GetRowIndex(double location) {
		if (IsGroupPanel && ItemsControl.IsGrouping) {
			for (var index = 0; index < InternalChildren.Count; index++) {
				location -= GetHeight(InternalChildren[index].DesiredSize);
				if (location <= 0) {
					return index;
				}
			}
			// v1.2.9 B4B-17：空 children 时原返回 -1，会把负 startIndex 传给 ItemRange；钳制到 0
			return Math.Max(0, InternalChildren.Count - 1);
		}
		var calculatedRowIndex = (int)Math.Floor(location / GetHeight(childSize));
		var maxRowIndex = (int)Math.Ceiling(Items.Count / (double)itemsPerRowCount);
		return Math.Max(Math.Min(calculatedRowIndex, maxRowIndex), 0);
	}

	/// <summary>
	/// 滚动到指定索引（由 WPF 框架的 ScrollIntoView 链调用）。
	///
	/// 原实现（移植自上游）在索引越界时抛 ArgumentOutOfRangeException、在
	/// itemsPerRowCount 为 0 时抛 InvalidOperationException —— 但本方法运行在
	/// 布局/滚动路径上（UI 线程），异常会直接终止进程。
	/// 而"要滚动到的索引刚好被移除"在文件管理器里是常态：后台文件监视器随时可能
	/// 增删列表项，此时调用方拿到的索引就是过期的。
	/// 故改为防御性处理：索引钳制到有效范围，列表为空或布局未就绪时直接返回（不滚动即可）
	/// </summary>
	protected override void BringIndexIntoView(int index) {
		if (Items.Count == 0 || itemsPerRowCount == 0) {
			return;  // 无项或尚未完成布局：无需滚动，静默返回
		}
		index = Math.Clamp(index, 0, Items.Count - 1);

		var offset = index / itemsPerRowCount * GetHeight(childSize);

		if (Orientation == Orientation.Horizontal) {
			SetHorizontalOffset(offset);
		} else {
			SetVerticalOffset(offset);
		}
	}

	protected override double GetLineUpScrollAmount() {
		return -Math.Min(childSize.Height * ScrollLineDeltaItem, Viewport.Height);
	}

	protected override double GetLineDownScrollAmount() {
		return Math.Min(childSize.Height * ScrollLineDeltaItem, Viewport.Height);
	}

	protected override double GetLineLeftScrollAmount() {
		return -Math.Min(childSize.Width * ScrollLineDeltaItem, Viewport.Width);
	}

	protected override double GetLineRightScrollAmount() {
		return Math.Min(childSize.Width * ScrollLineDeltaItem, Viewport.Width);
	}

	protected override double GetMouseWheelUpScrollAmount() {
		return -Math.Min(childSize.Height * MouseWheelDeltaItem, Viewport.Height);
	}

	protected override double GetMouseWheelDownScrollAmount() {
		return Math.Min(childSize.Height * MouseWheelDeltaItem, Viewport.Height);
	}

	protected override double GetMouseWheelLeftScrollAmount() {
		return -Math.Min(childSize.Width * MouseWheelDeltaItem, Viewport.Width);
	}

	protected override double GetMouseWheelRightScrollAmount() {
		return Math.Min(childSize.Width * MouseWheelDeltaItem, Viewport.Width);
	}

	protected override double GetPageUpScrollAmount() {
		return -Viewport.Height;
	}

	protected override double GetPageDownScrollAmount() {
		return Viewport.Height;
	}

	protected override double GetPageLeftScrollAmount() {
		return -Viewport.Width;
	}

	protected override double GetPageRightScrollAmount() {
		return Viewport.Width;
	}

	/* orientation aware helper methods */

	protected double GetX(Point point) {
		return Orientation == Orientation.Vertical ? point.X : point.Y;
	}

	protected double GetY(Point point) {
		return Orientation == Orientation.Vertical ? point.Y : point.X;
	}

	protected double GetWidth(Size size) {
		return Orientation == Orientation.Vertical ? size.Width : size.Height;
	}

	protected double GetHeight(Size size) {
		return Orientation == Orientation.Vertical ? size.Height : size.Width;
	}

	protected Size CreateSize(double width, double height) {
		return Orientation == Orientation.Vertical ? new Size(width, height) : new Size(height, width);
	}

	protected Rect CreateRect(double x, double y, double width, double height) {
		return Orientation == Orientation.Vertical ? new Rect(x, y, width, height) : new Rect(y, x, width, height);
	}
}