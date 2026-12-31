using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ExplorerX.Utils; 

/// <summary>
/// 延迟合并执行：多次调用 Start 只会在最后一次调用后 delay 时间触发一次 action。
/// 用于"频繁改动 + 延迟落盘"场景（如设置缓冲保存到注册表）。
/// v1.2.9：删除原 Flush(timeoutMs) API（B4A-18）——全树 grep 零调用点，且 timeoutMs 参数从未实现
/// （注释宣称的超时语义不存在，动作卡死时会无限阻塞退出）。需要"立即执行待触发动作"的场景
/// 由调用方自行 Stop + 同步执行（RegistryConfigure.Flush 即此模式）
/// </summary>
internal class DelayAction {
	public event Action? Action;

	private readonly object syncRoot = new();

	private DateTimeOffset desireFireTime = DateTimeOffset.MinValue;

	private bool isCancelled = true;

	private Task? task;

	private readonly TimeSpan delay;

	public DelayAction(TimeSpan delay, Action action) {
		this.delay = delay;
		Action = action;
	}

	/// <summary>
	/// 安排（或推迟）一次触发。已有等待中的任务会读到新时间继续等待，
	/// 因此不会出现"任务恰好判定完成 → 本次请求被丢弃"的竞态（原实现会丢）。
	/// </summary>
	public void Start() {
		lock (syncRoot) {
			desireFireTime = DateTimeOffset.Now + delay;
			isCancelled = false;
			if (task is { IsCompleted: false }) {
				return;   // 已有任务在等待：它会在循环中读到刚更新的时间
			}
			task = Task.Run(RunAsync);
		}
	}

	private async Task RunAsync() {
		while (true) {
			DateTimeOffset due;
			var fire = false;
			lock (syncRoot) {
				// v1.2.9：到期判定与"触发/取消"状态翻转收敛到同一锁内（B4A-20）——
				// 原实现先在锁外判定 now >= due 再 break、随后进锁触发：两步之间若有新的
				// Start() 把触发时间推后（并复位 isCancelled），本次会错误地提前触发。
				// 现取锁后复核 desireFireTime：未到期则继续等待，到期才翻转状态
				due = desireFireTime;
				if (DateTimeOffset.Now >= due) {
					if (isCancelled) {
						return;   // 已被 Stop()：本次触发取消（原语义：等待到点后静默退出）
					}
					isCancelled = true;   // 本次已触发
					task = null;          // 允许下一次 Start 创建新任务
					fire = true;
				}
			}
			if (fire) {
				// 异常隔离：回调失败（如注册表写入被拒）不应成为未观察任务异常，
				// 否则缓冲清理逻辑会被跳过（原实现无 try/catch）
				try {
					Action?.Invoke();
				} catch (Exception e) {
					Debug.WriteLine("[DelayAction] 延迟回调执行失败: " + e.Message);
				}
				return;
			}
			// 未到期：等待到本轮快照的时间点后重新循环。
			// 期间 Start() 若把时间推后，下一轮会读到新值继续等待（请求不丢失）；
			// v1.2.9：删除 TaskCanceledException 死捕获（B4A-19）——Task.Delay 未传 token，不会抛该异常
			await Task.Delay(due - DateTimeOffset.Now).ConfigureAwait(false);
		}
	}

	public void Stop() {
		lock (syncRoot) {
			isCancelled = true;
		}
	}
}
