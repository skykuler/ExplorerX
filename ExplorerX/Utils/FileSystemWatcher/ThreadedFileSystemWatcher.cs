using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ExplorerX.Utils;

/// <summary>
/// Changed事件是通过线程发起的，排在Queue里逐个调用
/// </summary>
public class ThreadedFileSystemWatcher : IFileSystemWatcher {
	public string Path {
		get => watcher.Path;
		set => watcher.Path = value;
	}

	public bool Enabled {
		get => watcher.EnableRaisingEvents;
		set => watcher.EnableRaisingEvents = value;
	}

	public Func<string, bool>? Filter { get; set; }

	public NotifyFilters NotifyFilter {
		get => watcher.NotifyFilter;
		set => watcher.NotifyFilter = value;
	}

	public event Action<FileSystemChangeEvent>? Changed;

	public event Action<Exception>? Error;

	/// <summary>
	/// v1.4.7（PF-006）：当前待分发的事件积压数（风暴合并判据——供订阅方判断是否处在事件风暴中）。
	/// </summary>
	public int QueueLength => changeQueue.Count;

	/// <summary>
	/// v1.4.7（PF-006）：清空尚未分发的积压事件。调用方据此改走一次全量刷新（重扫真实文件系统状态），
	/// 把风暴期间 O(事件数×项数) 的逐条增量替换为一次 O(N) 重扫。
	/// </summary>
	public void ClearPendingEvents() {
		while (changeQueue.TryDequeue(out _)) { }
	}
	
	private readonly ManualResetEvent waitHandle;
	private readonly CancellationTokenSource cts;
	private readonly Task workerTask;
	private readonly ConcurrentQueue<FileSystemChangeEvent> changeQueue;
	private readonly FileSystemWatcher watcher;
	private int disposed;

	public ThreadedFileSystemWatcher() {
		changeQueue = new ConcurrentQueue<FileSystemChangeEvent>();
		waitHandle = new ManualResetEvent(false);
		cts = new CancellationTokenSource();
		// v1.4.7（PF-012）：WorkingTask 是同步阻塞循环（WaitOne 无超时）——原 Task.Run 把 1 个线程池线程
		// 永久占住（每个打开的标签 1 个，空标签/休眠标签也占；池最小线程=核数，超出后注入缓慢）。
		// 改 LongRunning 专用线程（TaskScheduler 为其创建独立线程，不占线程池）
		workerTask = Task.Factory.StartNew(WorkingTask, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		watcher = new FileSystemWatcher {
			// 默认缓冲区为 8KB，解压/复制大量文件到当前目录时极易溢出。
			// 溢出后事件丢失，表现为文件列表长期缺项（原实现未设置该值，也未在 Error 中重扫）
			InternalBufferSize = 64 * 1024
		};
		watcher.Created += Watcher_OnCreated;
		watcher.Changed += Watcher_OnChanged;
		watcher.Renamed += Watcher_OnRenamed;
		watcher.Deleted += Watcher_OnDeleted;
		watcher.Error += Watcher_OnError;
	}

	private void WorkingTask() {
		while (true) {
			waitHandle.WaitOne();
			if (cts.IsCancellationRequested) {
				return;
			}
			waitHandle.Reset();
			var handler = Changed;
			if (handler == null) {
				changeQueue.Clear();
				continue;
			}
			while (changeQueue.TryDequeue(out var change)) {
				try {
					handler.Invoke(change);
				} catch (Exception e) {
					// 必须隔离：本线程是唯一的变更分发线程，处理器一旦抛异常，
					// 线程会永久退出 → 该标签页此后不再刷新任何文件变化（且无任何提示）
					// v1.3.1（P1-9 修复）：Error 的订阅者自身也可能抛 —— 必须再套一层，
					// 否则异常从 catch 内逃出，同样会杀死分发线程（保护形同虚设）
					try {
						Error?.Invoke(e);
					} catch {
						// 订阅者异常：此处无日志通道，静默是唯一安全选择
					}
				}
			}
		}
	}

	private void EnqueueEvent(WatcherChangeTypes changeType, string fullPath, string? oldFullPath = null) {
		if (Volatile.Read(ref disposed) != 0) {
			return;
		}
		changeQueue.Enqueue(new FileSystemChangeEvent(changeType, fullPath, oldFullPath));
		try {
			waitHandle.Set();
		} catch (ObjectDisposedException) {
			// A callback that began before Dispose may reach this point after worker exit.
		}
	}

	private void Watcher_OnCreated(object sender, FileSystemEventArgs e) {
		if (Changed != null && (Filter == null || Filter.Invoke(e.FullPath))) {
			EnqueueEvent(WatcherChangeTypes.Created, e.FullPath);
		}
	}

	private void Watcher_OnChanged(object sender, FileSystemEventArgs e) {
		if (Changed != null && (Filter == null || Filter.Invoke(e.FullPath))) {
			EnqueueEvent(e.ChangeType, e.FullPath);
		}
	}

	private void Watcher_OnRenamed(object sender, RenamedEventArgs e) {
		// 必须携带旧路径：列表需要先移除旧条目。
		// 原实现只传新路径，导致重命名后"旧名 + 新名"两条并存（幽灵项）
		if (Changed != null && (Filter == null || Filter.Invoke(e.FullPath))) {
			EnqueueEvent(WatcherChangeTypes.Renamed, e.FullPath, e.OldFullPath);
		}
	}

	private void Watcher_OnDeleted(object sender, FileSystemEventArgs e) {
		if (Changed != null && (Filter == null || Filter.Invoke(e.FullPath))) {
			EnqueueEvent(WatcherChangeTypes.Deleted, e.FullPath);
		}
	}

	private void Watcher_OnError(object sender, ErrorEventArgs e) {
		// v1.3.1（P1-9 修复）：本方法运行在 FileSystemWatcher 的回调线程上，
		// 订阅者抛出的异常会成为线程池未处理异常（可终止进程）—— 必须就地隔离
		try {
			Error?.Invoke(e.GetException());
		} catch {
			// 订阅者异常：无日志通道，静默
		}
	}

	public void Dispose() {
		if (Interlocked.Exchange(ref disposed, 1) != 0) {
			return;
		}
		watcher.Dispose();
		cts.Cancel();
		waitHandle.Set();
		// Only dispose synchronization primitives after WaitOne has returned.
		_ = workerTask.ContinueWith(_ => {
			waitHandle.Dispose();
			cts.Dispose();
		}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
	}
}
