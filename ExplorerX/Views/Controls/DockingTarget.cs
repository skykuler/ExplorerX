using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Animation;
using ExplorerX.Utils;
using HandyControl.Controls;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 这个控件会将自身停靠到<see cref="Target"/>，同时当<see cref="Target"/>改变时，会通过动画过渡到新的位置
/// 需要注意的是，停靠并不会更改自身的Parent，所以需要注意视觉树的覆盖关系以及是否会被裁剪
/// 请将本控件放在可以自由拉伸的父容器内，如Grid，且不要设置Row或者Column
/// </summary>
public class DockingTarget : SimplePanel {
	public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
		nameof(Target), typeof(FrameworkElement), typeof(DockingTarget), new PropertyMetadata(null, Target_OnChanged));

	public FrameworkElement? Target {
		get => (FrameworkElement?)GetValue(TargetProperty);
		set => SetValue(TargetProperty, value);
	}

	private static void Target_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var dt = (DockingTarget)d;
		if (e.OldValue is FrameworkElement oldTarget) {
			oldTarget.SizeChanged -= dt.Target_OnSizeChanged;
			oldTarget.Loaded -= dt.Target_OnLoaded;
		}
		if (e.NewValue is FrameworkElement newTarget) {
			newTarget.SizeChanged += dt.Target_OnSizeChanged;
			newTarget.Loaded += dt.Target_OnLoaded;
		}
		dt.MoveToTarget();
	}

	private void Target_OnLoaded(object sender, RoutedEventArgs e) {
		MoveToTarget();
	}

	private void Target_OnSizeChanged(object sender, SizeChangedEventArgs e) {
		MoveToTarget();
	}

	// 冻结的 Freezable：静态共享缓动函数不再有变更通知开销，且可安全跨线程/多实例共用
	// v1.4.7（F-028）：三处重复的 CreateFrozenCubicEase 已提取到 AnimationHelper
	private static readonly CubicEase CubicEase = AnimationHelper.CreateFrozenCubicEase();

	private ThicknessAnimation? animation;

	public DockingTarget() {
		Loaded += OnLoaded;
		// v1.2.9 B4B-22：卸载时退订目标事件——Target 的生命周期可能长于本控件
		// （如对话框关闭后目标仍在），订阅残留会阻止回收并继续触发无意义的 MoveToTarget
		Unloaded += OnUnloaded;
	}

	private void OnLoaded(object sender, RoutedEventArgs e) {
		// v1.2.9 B4B-22：Loaded 时对称恢复订阅（Unloaded 已退订），保证控件重挂载后仍跟随 Target。
		// 先 -= 再 += 防重复订阅
		if (Target is { } target) {
			target.SizeChanged -= Target_OnSizeChanged;
			target.SizeChanged += Target_OnSizeChanged;
			target.Loaded -= Target_OnLoaded;
			target.Loaded += Target_OnLoaded;
		}
		MoveToTarget();
	}

	private void OnUnloaded(object sender, RoutedEventArgs e) {
		if (Target is { } target) {
			target.SizeChanged -= Target_OnSizeChanged;
			target.Loaded -= Target_OnLoaded;
		}
	}

	private void MoveToTarget() {
		var target = Target;
		if (target == null) {
			return;
		}
		if (target.ActualWidth == 0 && target.ActualHeight == 0) {
			return;
		}

		// v1.2.9 B4B-22：Parent 非 FrameworkElement（模板重建瞬态、被移出视觉树等）时静默返回——
		// 原实现直接 throw，而本方法挂在 Target 的 SizeChanged/Loaded 事件链上，异常会逃逸到布局流程
		if (Parent is not FrameworkElement parent) {
			return;
		}

		var leftTop = target.TranslatePoint(new Point(), parent);
		var rightBottom = target.TranslatePoint(new Point(target.ActualWidth, target.ActualHeight), parent);
		if (leftTop == rightBottom) {
			return;
		}

		var thickness = new Thickness(leftTop.X, leftTop.Y, parent.ActualWidth - rightBottom.X, parent.ActualHeight - rightBottom.Y);
#if DEBUG
		// v1.2.9 B4B-22：原 Trace 无条件下进生产环境（噪音）；仅调试构建输出
		Trace.WriteLine(thickness);
#endif

		if (animation != null) {
			animation.To = thickness;
		} else {
			animation = new ThicknessAnimation(thickness, TimeSpan.FromMilliseconds(500)) {
				EasingFunction = CubicEase
			};
			animation.Completed += (_, _) => animation = null;
		}
		BeginAnimation(MarginProperty, animation);
	}
}