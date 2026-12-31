using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace ExplorerX.Command;

/// <summary>
/// 轻量命令实现。
///
/// 异常处理说明（原实现完全缺失，是"程序突然消失"与"点了没反应"的共同放大器）：
///   · 走 <see cref="Action"/> 重载的命令：命令体若是 <c>async void</c> 方法（Views 层多为如此），
///     内部异常无法被调用方捕获 → 直接抛到 DispatcherUnhandledException →
///     App 对该事件设 Handled=false → 进程立即终止；
///   · 走 <c>Func&lt;Task&gt;</c> 重载的命令：返回的 Task 被丢弃 → 异常无人观察，
///     静默消失（用户看到"点了没反应"，日志里也没有痕迹）。
/// 现在：Execute 逐个订阅者隔离异常；异步重载改为 async void 包装并 await + 捕获。
/// 捕获后统一写诊断日志（App.Log），保证"失败可见"而不再静默。
/// </summary>
public class SimpleCommand : ICommand {
	public event Action<object?>? Action;

	public SimpleCommand(Action action) {
		Action += _ => action();
	}

	public SimpleCommand(Action<object?> action) {
		Action += action;
	}

	public SimpleCommand(Func<Task> asyncAction) {
		Action += async _ => {
			try {
				await asyncAction().ConfigureAwait(true);
			} catch (Exception e) {
				LogFailure(e);
			}
		};
	}

	public SimpleCommand(Func<object?, Task> asyncAction) {
		Action += async o => {
			try {
				await asyncAction(o).ConfigureAwait(true);
			} catch (Exception e) {
				LogFailure(e);
			}
		};
	}

	public bool CanExecute(object? parameter) => true;

	/// <summary>
	/// 执行命令。逐个订阅者隔离异常：任一订阅者抛异常都不应中断其它订阅者，
	/// 更不能让异常逃逸到 WPF 命令框架（后者会终止进程）
	/// </summary>
	public void Execute(object? parameter) {
		var handlers = Action;
		if (handlers == null) {
			return;
		}
		foreach (var handler in handlers.GetInvocationList()) {
			try {
				((Action<object?>)handler).Invoke(parameter);
			} catch (Exception e) {
				LogFailure(e);
			}
		}
	}

	/// <summary>
	/// 记录命令执行失败。日志不可用时也不能再抛异常（否则保护形同虚设）
	/// </summary>
	private static void LogFailure(Exception e) {
		try {
			App.Log("[SimpleCommand] 命令执行失败: " + e);
		} catch {
			// 忽略：日志失败不影响主流程
		}
	}

	public event EventHandler? CanExecuteChanged;
}
