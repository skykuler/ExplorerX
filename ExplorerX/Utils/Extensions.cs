using System.Windows;

namespace ExplorerX.Utils; 

/// <summary>
/// 一些拓展方法
/// </summary>
internal static class Extensions {
	/// <summary>
	/// v1.2.25：从任意输入事件源向上查找祖先元素 T（含"内容元素"链）。
	///
	/// 与 HandyControl 的 FindParent&lt;T&gt; 的差别（不可替换）：后者只处理 Run 一种内容元素，
	/// 且 VisualTreeHelper.GetParent 失败时无法回退。鼠标点击**文本内容**时 e.OriginalSource
	/// 可能是 Run 等内容元素（ContentElement，不在视觉树链上）或未启用内容父链的中间元素，
	/// 原实现会直接返回 null，被调用方误判为"点击发生在目标之外"。
	/// 本方法逐级处理：内容元素先经逻辑父链回到常规树 → 视觉树 → 逻辑树兜底。
	/// </summary>
	public static T? FindAncestor<T>(this object? source) where T : class {
		var current = source as DependencyObject;
		var guard = 0;   // 防御异常树结构（自引用/环）导致死循环
		while (current != null && guard++ < 512) {
			if (current is T matched) {
				return matched;
			}
			current = NextParent(current);
		}
		return null;
	}

	private static DependencyObject? NextParent(DependencyObject current) {
		// 内容元素（Run 等）：其父级在逻辑内容树，必须先跳回，视觉树 API 对其无效
		if (current is System.Windows.ContentElement contentElement) {
			return (contentElement as System.Windows.FrameworkContentElement)?.Parent
			       ?? System.Windows.ContentOperations.GetParent(contentElement)
			       ?? TryGetLogicalParent(contentElement);
		}
		try {
			return System.Windows.Media.VisualTreeHelper.GetParent(current) ?? TryGetLogicalParent(current);
		} catch {
			// 非 Visual 的 DependencyObject（或视图尚未接入视觉树）：退化为逻辑树
			return TryGetLogicalParent(current);
		}
	}

	private static DependencyObject? TryGetLogicalParent(DependencyObject current) {
		try {
			return System.Windows.LogicalTreeHelper.GetParent(current);
		} catch {
			return null;
		}
	}

	public static DragDropEffects GetActualEffect(this DragDropEffects effects) {
		if (effects.HasFlag(DragDropEffects.Move)) {
			return DragDropEffects.Move;
		}
		if (effects.HasFlag(DragDropEffects.Copy)) {
			return DragDropEffects.Copy;
		}
		if (effects.HasFlag(DragDropEffects.Link)) {
			return DragDropEffects.Link;
		}
		if (effects.HasFlag(DragDropEffects.Scroll)) {
			return DragDropEffects.Scroll;
		}
		return DragDropEffects.None;
	}
}