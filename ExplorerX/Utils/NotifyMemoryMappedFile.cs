using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace ExplorerX.Utils;

/// <summary>
/// 一个内存映射文件，但是可以等待写入
/// </summary>
internal class NotifyMemoryMappedFile : IDisposable {
	private readonly long capacity;
	private readonly MemoryMappedFile mmf;
	/// <summary>
	/// Write或者Read时必须先锁定
	/// </summary>
	private readonly Mutex mutex;
	private readonly Semaphore semaphore;

	public NotifyMemoryMappedFile(string name, long capacity, bool createNew) {
		Debug.Assert(capacity > 4);  // 前4字节存储写入的数据的长度
		this.capacity = capacity;
		mutex = new Mutex(false, name + "Mutex");
		var semName = name + "Semaphore";
		if (createNew) {
			mmf = MemoryMappedFile.CreateNew(name, capacity);
			semaphore = new Semaphore(0, 1, semName);
		} else {
			// 主实例创建 IPC 与第二实例打开 IPC 之间存在窗口期（主实例可能仍在初始化数据库），
			// 因此重试若干次，避免偶发的"信号量尚未创建"导致的失败
			Semaphore? opened = null;
			for (var i = 0; i < 20; i++) {
				if (Semaphore.TryOpenExisting(semName, out opened)) {
					break;
				}
				opened = null;
				Thread.Sleep(20);
			}
			semaphore = opened ?? throw new InvalidOperationException("无法打开IPC信号量：" + semName);
			mmf = MemoryMappedFile.OpenExisting(name);
		}
	}

	/// <summary>
	/// 阻塞当前线程，直到调用了Write
	/// </summary>
	public void WaitForModified() {
		// v1.2.9：删除 AbandonedMutexException 死捕获（B4A-17）——该异常只由 Mutex.WaitOne 抛出，
		// Semaphore.WaitOne 没有"被放弃"语义（持有者线程退出时信号量计数照常保留）；下方两处
		// mutex.WaitOne 的捕获才是真实语义，保留（进程崩溃导致互斥量被放弃时按"已获得锁"处理即正确）
		semaphore.WaitOne();
	}

	/// <summary>
	/// 将数据写入区域，请注意，之前的数据会被覆盖（如果没读取的话）
	/// </summary>
	/// <param name="data"></param>
	public void Write(ReadOnlySpan<byte> data) {
		if (data.Length + 4 > capacity) {  // 边界校验：防止写入越界
			throw new ArgumentException($"数据过长（{data.Length} 字节），IPC 缓冲区容量为 {capacity} 字节");
		}
		try {
			mutex.WaitOne();
		} catch (AbandonedMutexException) { }
		try {
			using var stream = mmf.CreateViewStream(0, capacity, MemoryMappedFileAccess.ReadWrite);
			var buf = new byte[4];
			if (stream.Read(buf) != 4) {
				throw new IOException();
			}
			stream.Seek(0, SeekOrigin.Begin);
			stream.Write(BitConverter.GetBytes(data.Length));
			stream.Write(data);
			var len = BitConverter.ToInt32(buf);
			if (len == 0) {  // 信息已被读取才释放，不然就不释放，相当于直接覆写
				semaphore.Release();
			}
		} finally {
			mutex.ReleaseMutex();  // 确保异常时也释放，避免互斥量泄漏导致后续读写永久阻塞
		}
	}

	/// <summary>
	/// 读取数据，如果没有数据或者长度不匹配，返回null
	/// </summary>
	/// <returns></returns>
	public byte[]? Read() {
		try {
			mutex.WaitOne();
		} catch (AbandonedMutexException) { }
		try {
			using var stream = mmf.CreateViewStream(0, capacity, MemoryMappedFileAccess.ReadWrite);
			Span<byte> length = stackalloc byte[4];
			if (stream.Read(length) == 4) {
				var size = BitConverter.ToInt32(length);
				if (size <= 0 || size > capacity - 4) {  // 长度非法（尚未写入或数据损坏）
					// 重置长度字段：否则发送方会误判"数据未被读取"而不再发出信号，导致接收端永久阻塞
					stream.Seek(0, SeekOrigin.Begin);
					stream.Write(BitConverter.GetBytes(0));
					return null;
				}
				var buf = new byte[size];
				var len = stream.Read(buf, 0, size);
				stream.Seek(0, SeekOrigin.Begin);
				stream.Write(BitConverter.GetBytes(0));
				if (len == size) {
					return buf;
				}
			}
			return null;
		} finally {
			mutex.ReleaseMutex();
		}
	}

	private volatile bool disposed;

	public void Dispose() {
		// v1.3.8（结构性 P2 修复）：加幂等标志。
		// 三个成员各自的 Dispose 本身是幂等的，但**与 Read()/Write() 并发不安全** ——
		// App.OnExit 处置时 IpcWork 可能正阻塞在 semaphore.WaitOne() 上，
		// 此时对方会抛 ObjectDisposedException（v1.3.1 已在轮询循环内捕获）。
		// 只执行一次的语义更清晰，也便于将来排查"谁先释放"。
		if (disposed) {
			return;
		}
		disposed = true;
		mmf.Dispose();
		mutex.Dispose();
		semaphore.Dispose();
	}
}