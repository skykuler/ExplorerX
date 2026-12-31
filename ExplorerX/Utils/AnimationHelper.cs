using System.Windows.Media.Animation;

namespace ExplorerX.Utils;

/// <summary>
/// 动画共享资源（v1.4.7 F-028：合并 DockingTarget / SplitGrid / FluentTabControl 三份重复实现）。
/// </summary>
internal static class AnimationHelper {
	/// <summary>
	/// 创建冻结的 EaseInOut 立方缓动：冻结的 Freezable 无变更通知开销，且可安全跨线程/多实例共用。
	/// </summary>
	public static CubicEase CreateFrozenCubicEase() {
		var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
		ease.Freeze();
		return ease;
	}
}
