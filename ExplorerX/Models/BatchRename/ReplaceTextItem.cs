using System;
using System.Text.RegularExpressions;
using System.Windows;

namespace ExplorerX.Models.BatchRename;

/// <summary>
/// 替换文本，左边替换为右边，支持正则
/// </summary>
internal class ReplaceTextItem : DependencyObject {
	public static readonly DependencyProperty LeftProperty = DependencyProperty.Register(
		nameof(Left), typeof(string), typeof(ReplaceTextItem), new PropertyMetadata(string.Empty, PropertyChangedCallback));

	public string Left {
		get => (string)GetValue(LeftProperty);
		set => SetValue(LeftProperty, value);
	}

	public static readonly DependencyProperty RightProperty = DependencyProperty.Register(
		nameof(Right), typeof(string), typeof(ReplaceTextItem), new PropertyMetadata(string.Empty, PropertyChangedCallback));

	public string Right {
		get => (string)GetValue(RightProperty);
		set => SetValue(RightProperty, value);
	}

	private static void PropertyChangedCallback(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		((ReplaceTextItem)d).Changed?.Invoke();
	}

	/// <summary>
	/// 正则匹配的超时时间。
	/// Regex 未设置超时时，复杂模式（如嵌套量词 a+)+ 之类的输入）在大文件名列表上可能
	/// 触发灾难性回溯（ReDoS），把后台计算任务卡住；2 秒足够正常替换，超时即放弃该条规则。
	/// </summary>
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

	/// <summary>
	/// 对"显示名"应用本规则（按正则替换）。
	/// v1.2.9：B4A-70 —— 形参原名 originalFullPath 有误导：调用方（BatchRenameControl 的
	/// ReplaceTextItems.Aggregate）传入的是 DisplayText（纯文件名、含扩展名），替换作用于整名，
	/// 并不是完整路径，也不做"仅主名不含扩展名"的特殊处理
	/// </summary>
	public string Replace(string displayName) {
		if (Left == string.Empty) {
			return displayName;
		}
		try {
			// 保持"按正则替换"的既有语义（左侧可以是正则），但把两类失败兜底为"返回原文"，
			// 单条规则不生效而不影响其它规则与整体流程：
			// 1) 非法正则（未闭合的 '['、'(' 等）原先直接抛 ArgumentException，被上层
			//    StartApplyTask 的 catch 记录到日志后吞掉——界面毫无提示，用户不知道问题出在正则；
			//    现在非法输入会由界面上"查找"框的 VerifyFunc 即时以红字提示（见 BatchRenameControl）。
			// 2) 正则匹配超时（ReDoS 防护），见 RegexTimeout。
			return Regex.Replace(displayName, Left, Right, RegexOptions.None, RegexTimeout);
		} catch (RegexMatchTimeoutException) {
			return displayName;
		} catch (ArgumentException) {
			return displayName;
		}
	}

	public event Action? Changed;
}