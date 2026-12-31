using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using HandyControl.Tools.Interop;

namespace HandyControl.Controls;

/// <summary>
/// 拖放一个控件时，可以Show这个窗口，是一个跟随鼠标的控件
/// </summary>
public sealed class DragPreviewWindow : System.Windows.Window {
	private Point cursorPoint;

	// v1.4.7（PF-029）：缓存窗口句柄与 DPI，避免每次跟随移动都重新查询
	private readonly IntPtr hwnd;
	private readonly double dpiScaleX;
	private readonly double dpiScaleY;

	public DragPreviewWindow(FrameworkElement element, Point cursorPoint, double opacity, bool useVisualBrush) {
		var scale = VisualTreeHelper.GetDpi(this);
		dpiScaleX = scale.DpiScaleX;
		dpiScaleY = scale.DpiScaleY;
		this.cursorPoint = new Point(cursorPoint.X / dpiScaleX, cursorPoint.Y / dpiScaleY);
		Opacity = opacity;
		Topmost = true;
		ShowInTaskbar = false;
		IsHitTestVisible = false;
		AllowsTransparency = true;
		WindowStyle = WindowStyle.None;
		ResizeMode = ResizeMode.NoResize;
		if (useVisualBrush) {
			Background = new VisualBrush(element);
			Width = element.RenderSize.Width;
			Height = element.RenderSize.Height;
		} else {
			Background = null;
			Content = element;
			SizeToContent = SizeToContent.WidthAndHeight;
		}
		BorderBrush = null;
		hwnd = new WindowInteropHelper(this).EnsureHandle();
		var mousePos = InteropMethods.GetCursorPos();
		SetPosition(mousePos.X - cursorPoint.X, mousePos.Y - cursorPoint.Y);
		InteropMethods.SetWindowLongPtr32(hwnd, -20, (IntPtr)0x20);  // 设置鼠标穿透
	}

	/// <summary>
	/// 创建一个DragDropWindow并显示
	/// </summary>
	/// <param name="element">要显示的元素</param>
	/// <param name="cursorPoint">鼠标所处的位置</param>
	/// <param name="opacity"></param>
	/// <param name="useVisualBrush">如果为true，那就使用VisualBrush，相当于显示element的副本；如果为false，那就是把element当做窗口的Content，此时要确保element没有父级</param>
	public static DragPreviewWindow Show(FrameworkElement element, Point cursorPoint, double opacity = 1d, bool useVisualBrush = true) {
		var window = new DragPreviewWindow(element, cursorPoint, opacity, useVisualBrush);
		window.Show();
		return window;
	}

	public void MoveWithCursor() {
		// v1.4.7（PF-029）：隐藏期不推窗口（原实现每个 GiveFeedback/DragOver 都把隐藏窗 SetWindowPos 两次）
		if (!IsVisible) {
			return;
		}
		var mousePos = InteropMethods.GetCursorPos();
		SetPosition(mousePos.X - cursorPoint.X, mousePos.Y - cursorPoint.Y);
	}

	private void SetPosition(double left, double top) {
		// v1.4.7（PF-029）：SetWindowPos 一次到位（原 Left=/Top= 两次赋值 = 两次 SetWindowPos + 布局失效）
		InteropMethods.SetWindowPos(hwnd, IntPtr.Zero,
			(int)Math.Round(left), (int)Math.Round(top), 0, 0,
			(int)(InteropValues.WindowPositionFlags.SWP_NOSIZE
				| InteropValues.WindowPositionFlags.SWP_NOZORDER
				| InteropValues.WindowPositionFlags.SWP_NOACTIVATE));
	}
}