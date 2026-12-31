using System.Threading;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Services;

namespace ExplorerX.Utils.Collections.Internals;

public sealed class DispatchedObservableCollection<T> : ObservableCollectionBase<T>, IReadOnlyObservableCollection<T>, IList<T>, IList {
	private readonly ConcurrentQueue<PendingEvent<T>> pendingEvents = new();
	private readonly ConcurrentObservableCollection<T> collection;
	private readonly Dispatcher dispatcher;

	/// <summary>
	/// 是否已向 Dispatcher 排入一次处理（0/1）。
	/// 后台线程会并发读写，改用 Interlocked/Volatile 原子访问（原 bool 非 volatile：
	/// 既可能读到过期值导致漏调度事件，也可能两个线程同时判定"未排入"而重复排入）
	/// </summary>
	private int isDispatcherPending;

	public DispatchedObservableCollection(ConcurrentObservableCollection<T> collection, Dispatcher dispatcher, bool useHash)
		: this(collection, dispatcher, useHash, null) {
	}

	/// <summary>v1.4.7（PF-010）：带判重比较器（与源集合同一口径）</summary>
	public DispatchedObservableCollection(ConcurrentObservableCollection<T> collection, Dispatcher dispatcher, bool useHash, IEqualityComparer<T>? comparer)
		: base(collection, useHash, comparer) {
		this.collection = collection;
		this.dispatcher = dispatcher;
	}

	private void AssertIsOnDispatcherThread() {
		if (!dispatcher.CheckAccess()) {
			var currentThreadId = Environment.CurrentManagedThreadId;
			throw new InvalidOperationException("The collection must be accessed from the dispatcher thread only. Current thread ID: " + currentThreadId.ToString(CultureInfo.InvariantCulture));
		}
	}

	public int Count {
		get {
			AssertIsOnDispatcherThread();
			return Items.Count;
		}
	}

	bool ICollection<T>.IsReadOnly {
		get {
			AssertIsOnDispatcherThread();
			return ((ICollection<T>)collection).IsReadOnly;
		}
	}

	int ICollection.Count {
		get {
			AssertIsOnDispatcherThread();
			return Count;
		}
	}

	object ICollection.SyncRoot {
		get {
			AssertIsOnDispatcherThread();
			return ((ICollection)Items).SyncRoot;
		}
	}

	bool ICollection.IsSynchronized {
		get {
			AssertIsOnDispatcherThread();
			return ((ICollection)Items).IsSynchronized;
		}
	}

	bool IList.IsReadOnly {
		get {
			AssertIsOnDispatcherThread();
			return ((IList)Items).IsReadOnly;
		}
	}

	bool IList.IsFixedSize {
		get {
			AssertIsOnDispatcherThread();
			return ((IList)Items).IsFixedSize;
		}
	}

	object? IList.this[int index] {
		get {
			AssertIsOnDispatcherThread();
			return this[index];
		}

		set {
			// it will immediately modify both collections as we are on the dispatcher thread
			CollectionArgument.AssertType<T>(value, nameof(value));
			AssertIsOnDispatcherThread();
			collection[index] = (T)value!;
		}
	}

	T IList<T>.this[int index] {
		get {
			AssertIsOnDispatcherThread();
			return this[index];
		}
		set {
			// it will immediately modify both collections as we are on the dispatcher thread
			AssertIsOnDispatcherThread();
			collection[index] = value;
		}
	}

	public IEnumerator<T> GetEnumerator() {
		AssertIsOnDispatcherThread();
		return Items.GetEnumerator();
	}

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	public void CopyTo(T[] array, int arrayIndex) {
		AssertIsOnDispatcherThread();
		Items.CopyTo(array, arrayIndex);
	}

	public int IndexOf(T item) {
		AssertIsOnDispatcherThread();
		return Items.IndexOf(item);
	}

	public bool Contains(T item) {
		AssertIsOnDispatcherThread();
		return Items.Contains(item);
	}

	public T this[int index] {
		get {
			AssertIsOnDispatcherThread();
			return Items[index];
		}
	}

	internal void EnqueueReplace(int index, T value) {
		EnqueueEvent(PendingEvent.Replace(index, value));
	}

	internal void EnqueueAdd(T item) {
		EnqueueEvent(PendingEvent.Add(item));
	}

	internal void EnqueueAddRange(System.Collections.Immutable.ImmutableList<T> items) {
		EnqueueEvent(PendingEvent.AddRange(items));
	}

	internal void EnqueueRemove(T item) {
		EnqueueEvent(PendingEvent.Remove(item));
	}

	internal void EnqueueRemoveAt(int index) {
		EnqueueEvent(PendingEvent.RemoveAt<T>(index));
	}

	internal void EnqueueClear() {
		EnqueueEvent(PendingEvent.Clear<T>());
	}

	internal void EnqueueInsert(int index, T item) {
		EnqueueEvent(PendingEvent.Insert(index, item));
	}

	private void EnqueueEvent(PendingEvent<T> @event) {
		pendingEvents.Enqueue(@event);
		ProcessPendingEventsOrDispatch();
	}

	private void ProcessPendingEventsOrDispatch() {
		if (!dispatcher.CheckAccess()) {
			// Interlocked.Exchange 原子地"检查并置位"：并发入队时只有一个线程会排入 Dispatcher
			if (Interlocked.Exchange(ref isDispatcherPending, 1) == 0) {
				dispatcher.BeginInvoke(ProcessPendingEvents);
			}

			return;
		}

		ProcessPendingEvents();
	}

	/// <summary>
	/// 每轮 ProcessPendingEvents 最多处理的事件条数（B4A-05）。
	/// 后台突发大量变更（如大目录一次性 AddRange 数千条、回收站批量 Add）时，
	/// 一次抽干队列会让 UI 线程在本轮内长时间无法处理输入与渲染；
	/// 超出的部分留给下一轮（重新排入 Dispatcher），让 UI 线程在轮次之间获得响应机会
	/// </summary>
	private const int MaxEventsPerRound = 1000;

	/// <summary>
	/// 在 Dispatcher 线程上逐条应用排队的事件。
	/// 每条事件独立 try/catch：某条事件失败（如索引越界）不能让 UI 线程崩溃、
	/// 也不能让剩余事件被丢弃；本轮出现失败时最后做一次全量 Reset 重新对齐视图与集合
	/// </summary>
	private void ProcessPendingEvents() {
		Volatile.Write(ref isDispatcherPending, 0);
		var needsResync = false;
		var processed = 0;
		while (processed < MaxEventsPerRound && pendingEvents.TryDequeue(out var pendingEvent)) {
			processed++;
			try {
				ProcessPendingEvent(pendingEvent);
			} catch (Exception e) {
				LogError(e);
				needsResync = true;
			}
		}

		if (needsResync) {
			// V129-03：Reset 前清空待处理队列——本轮残留的增量事件（Remove/Replace 携带的是
			// Reset 之前的旧索引，且相对旧状态）若在 Reset 之后重放，会与重置后的视图静默分叉
			// （门槛：单轮 >1000 积压且前 1000 条内有失败，极稀有）。源集合始终包含全部已生效变更，
			// 以源集合为快照的 Reset 即完整正确终态——清空不会丢失最终状态；此处只操作事件队列，
			// 不动 isDispatcherPending（Interlocked 自续期标志），无调度交互
			while (pendingEvents.TryDequeue(out _)) { }
			try {
				// 以源集合为准做全量同步：集合与视图索引错位后，后续事件会持续失败
				Reset(System.Collections.Immutable.ImmutableList.CreateRange(collection));
			} catch (Exception e) {
				LogError(e);
			}
		}

		// v1.2.9：本轮达到上限且队列仍有积压 → 重新排入 Dispatcher（B4A-05）。
		// 后台线程的后续 Enqueue 也会重新排入，但"事件早于本轮开始入队"的积压没有其他唤醒源，
		// 必须在这里自续期；Interlocked 保证与并发 Enqueue 的调度只有一个生效
		if (processed >= MaxEventsPerRound && !pendingEvents.IsEmpty) {
			if (Interlocked.Exchange(ref isDispatcherPending, 1) == 0) {
				dispatcher.BeginInvoke(ProcessPendingEvents);
			}
		}
	}

	private void ProcessPendingEvent(PendingEvent<T> pendingEvent) {
		switch (pendingEvent.Type) {
		case PendingEventType.Add:
			AddItem(pendingEvent.Item);
			break;

		case PendingEventType.AddRange:
			AddItems(pendingEvent.Items!);
			break;

		case PendingEventType.Remove:
			RemoveItem(pendingEvent.Item);
			break;

		case PendingEventType.Clear:
			ClearItems();
			break;

		case PendingEventType.Insert:
			InsertItem(pendingEvent.Index, pendingEvent.Item);
			break;

		case PendingEventType.InsertRange:
			InsertItems(pendingEvent.Index, pendingEvent.Items!);
			break;

		case PendingEventType.RemoveAt:
			RemoveItemAt(pendingEvent.Index);
			break;

		case PendingEventType.Replace:
			ReplaceItem(pendingEvent.Index, pendingEvent.Item);
			break;

		case PendingEventType.Reset:
			Reset(pendingEvent.Items!);
			break;
		}
	}

	/// <summary>
	/// 记录事件处理失败。日志服务自身不可用（未注册/已释放）时也不能再抛异常
	/// </summary>
	private static void LogError(Exception e) {
		try {
			Service.Resolve<ILoggerService>().Exception(e, false);
		} catch (Exception logError) {
			Debug.WriteLine("[DispatchedObservableCollection] 记录异常失败: " + logError.Message + "；原始异常: " + e);
		}
	}

	void IList<T>.Insert(int index, T item) {
		// it will immediately modify both collections as we are on the dispatcher thread
		AssertIsOnDispatcherThread();
		collection.Insert(index, item);
	}

	void IList<T>.RemoveAt(int index) {
		// it will immediately modify both collections as we are on the dispatcher thread
		AssertIsOnDispatcherThread();
		collection.RemoveAt(index);
	}

	void ICollection<T>.Add(T item) {
		// it will immediately modify both collections as we are on the dispatcher thread
		AssertIsOnDispatcherThread();
		collection.Add(item);
	}

	void ICollection<T>.Clear() {
		// it will immediately modify both collections as we are on the dispatcher thread
		AssertIsOnDispatcherThread();
		collection.Clear();
	}

	bool ICollection<T>.Remove(T item) {
		// it will immediately modify both collections as we are on the dispatcher thread
		AssertIsOnDispatcherThread();
		return collection.Remove(item);
	}

	void ICollection.CopyTo(Array array, int index) {
		((ICollection)Items).CopyTo(array, index);
	}

	int IList.Add(object? value) {
		// it will immediately modify both collections as we are on the dispatcher thread
		CollectionArgument.AssertType<T>(value, nameof(value));
		AssertIsOnDispatcherThread();
		return ((IList)collection).Add(value);
	}

	bool IList.Contains(object? value) {
		// it will immediately modify both collections as we are on the dispatcher thread
		CollectionArgument.AssertType<T>(value, nameof(value));
		AssertIsOnDispatcherThread();
		return ((IList)collection).Contains(value);
	}

	void IList.Clear() {
		// it will immediately modify both collections as we are on the dispatcher thread
		AssertIsOnDispatcherThread();
		((IList)collection).Clear();
	}

	int IList.IndexOf(object? value) {
		// it will immediately modify both collections as we are on the dispatcher thread
		CollectionArgument.AssertType<T>(value, nameof(value));
		AssertIsOnDispatcherThread();
		return Items.IndexOf((T)value!);
	}

	void IList.Insert(int index, object? value) {
		// it will immediately modify both collections as we are on the dispatcher thread
		CollectionArgument.AssertType<T>(value, nameof(value));
		AssertIsOnDispatcherThread();
		((IList)collection).Insert(index, value);
	}

	void IList.Remove(object? value) {
		// it will immediately modify both collections as we are on the dispatcher thread
		CollectionArgument.AssertType<T>(value, nameof(value));
		AssertIsOnDispatcherThread();
		((IList)collection).Remove(value);
	}

	void IList.RemoveAt(int index) {
		// it will immediately modify both collections as we are on the dispatcher thread
		AssertIsOnDispatcherThread();
		((IList)collection).RemoveAt(index);
	}
}
