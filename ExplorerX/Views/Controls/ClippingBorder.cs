using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ExplorerX.Views.Controls; 

/// <summary>
/// 可以根据圆角来裁剪内容
/// </summary>
/// <remarks>
/// v0.3（ClearType 恢复）：原实现把圆角裁剪做成 <c>Child.OpacityMask = VisualBrush(圆角 Border)</c>。
/// 但 OpacityMask 会让 WPF 把整个子树先渲染到带 alpha 的离屏中间表面再合成 —— 该路径下 ClearType 被
/// 静默降级为灰度抗锯齿（实测：列表区域全部文字 chroma≈0）。圆角裁剪本身用 <see cref="UIElement.Clip"/>
/// 的 RectangleGeometry 即可达到同样效果，而 Clip 不会触发离屏合成（实测 ClearType 保持）。
/// 于是改为：给 Child 设置圆角矩形 Clip，并在尺寸/圆角/边框厚度变化时同步更新。
/// </remarks>
public class ClippingBorder : Border {
	private RectangleGeometry? childClip;

	public override UIElement Child {
		get => base.Child;
		set {
			// 替换/清空前先复位旧 Child 的裁剪（被移出的元素若被复用，残留裁剪会跟着它出现在新位置）
			if (base.Child != null) {
				base.Child.Clip = null;
			}
			// 判空：WPF 允许把 Child 设为 null（清空内容），此时不能访问 Child 成员
			if (value == null) {
				base.Child = null;
				return;
			}
			base.Child = value;
			UpdateChildClip();
		}
	}

	protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) {
		base.OnRenderSizeChanged(sizeInfo);
		UpdateChildClip();
	}

	/// <summary>
	/// 按当前尺寸 / 圆角 / 边框厚度，为 Child 计算圆角矩形裁剪区域。
	/// Child 在 Border 内从 (BorderThickness) 开始排布，故裁剪矩形用 Child 自身坐标系 (0,0)-(w,h)，
	/// 半径取圆角外半径减去边框厚度（不出现负值）。
	/// </summary>
	private void UpdateChildClip() {
		if (base.Child is not { } child) {
			return;
		}
		var w = ActualWidth - BorderThickness.Left - BorderThickness.Right;
		var h = ActualHeight - BorderThickness.Top - BorderThickness.Bottom;
		if (w <= 0 || h <= 0) {
			child.Clip = null;
			return;
		}
		var radius = Math.Max(0d, Math.Max(CornerRadius.TopLeft, CornerRadius.BottomRight) - Math.Max(BorderThickness.Left, BorderThickness.Top));
		childClip ??= new RectangleGeometry();
		childClip.Rect = new Rect(0, 0, w, h);
		childClip.RadiusX = radius;
		childClip.RadiusY = radius;
		if (!ReferenceEquals(child.Clip, childClip)) {
			child.Clip = childClip;
		}
	}
}
