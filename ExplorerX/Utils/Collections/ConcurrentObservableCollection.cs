using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Windows;
using System.Windows.Threading;
using ExplorerX.Utils.Collections.Internals;

namespace ExplorerX.Utils.Collections;

/// <summary>
/// Thread-safe collection. You can safely bind it to a WPF control using the property <see cref="AsObservable"/>.
/// </summary>
public sealed class ConcurrentObservableCollection<T> : IList<T>, IReadOnlyList<T>, IList {
	private readonly Dispatcher dispatcher;
	private readonly object lockObj = new();

	/// <summary>
	/// v1.4.7（PF-010）：可选的判重/查找比较器（如按 FullPath 忽略大小写）。
	/// 仅当 UseHashSet=true 时生效：itemSet 与视图层 Set 都用它建立哈希索引，
	/// 从而 <see cref="AddIfNotExists(T)"/> 可 O(1) 命中（替代 O(N) 谓词扫描）。
	/// </summary>
	private readonly IEqualityComparer<T>? comparer;

	private ImmutableList<T> items = ImmutableList<T>.Empty;
	private DispatchedObservableCollection<T>? observableCollection;

	/// <summary>
	/// 源集合层的判重集合（B4A-03），仅当 <see cref="UseHashSet"/> 为 true 时存在。
	/// 与视图层（DispatchedObservableCollection 的 Set）使用同一比较器（<c>EqualityComparer&lt;T&gt;.Default</c>），
	/// 保证"源集合有、视图没有"的分叉不再出现：原实现去重只在视图层做，
	/// watcher 并发路径经 Add 加入的重复路径条目会留在源集合（Count 分叉、删除只移除一份的幽灵条目）。
	/// 在 lockObj 锁内与 items 同步维护，见各变更方法
	/// </summary>
	private HashSet<T>? itemSet;

	public ConcurrentObservableCollection()
		: this(Application.Current.Dispatcher) {
	}

	public ConcurrentObservableCollection(Dispatcher dispatcher)
		: this(dispatcher, null) {
	}

	/// <summary>
	/// v1.4.7（PF-010）：可传入判重/查找用比较器（如按 FullPath 忽略大小写）。
	/// 必须与 <see cref="UseHashSet"/> 配合：集合判重与视图层去重使用同一比较器（同一口径）。
	/// </summary>
	public ConcurrentObservableCollection(Dispatcher dispatcher, IEqualityComparer<T>? comparer) {
		this.dispatcher = dispatcher;
		this.comparer = comparer;
	}

	/// <summary>
	/// 使用 HashSet 判重（去重）。
	/// 必须在首次访问 <see cref="AsObservable"/> 之前设置：AsObservable 会按当时的取值
	/// 创建内部去重集合，之后再改会静默失效（原实现为可自由读写的自动属性，调用方无从察觉），
	/// 故在视图集合已创建后设置直接抛异常
	/// </summary>
	public bool UseHashSet {
		get => useHashSet;
		set {
			lock (lockObj) {
				if (observableCollection != null) {
					throw new InvalidOperationException("UseHashSet 必须在访问 AsObservable 之前设置，视图集合创建后无法修改");
				}
				useHashSet = value;
				// v1.2.9：源集合判重集合同步初始化（B4A-03）——按当前 items 建初始镜像；
				// 置 false 时丢弃。视图集合的 Set 在 AsObservable 创建时按同样的源内容构建，二者此后各自镜像同一序列
				// v1.4.7（PF-010）：按构造时提供的比较器建索引（null = 默认比较器，行为不变）
				itemSet = value ? new HashSet<T>(items, comparer) : null;
			}
		}
	}

	private bool useHashSet;

	public DispatchedObservableCollection<T> AsObservable {
		get {
			lock (lockObj) {
				// v1.4.7（PF-010）：视图层去重集合使用同一比较器，保持源/视图镜像口径一致
				return observableCollection ??= new DispatchedObservableCollection<T>(this, dispatcher, UseHashSet, comparer);
			}
		}
	}

	bool ICollection<T>.IsReadOnly => false;

	public int Count => items.Count;

	bool IList.IsReadOnly => false;

	bool IList.IsFixedSize => false;

	int ICollection.Count => Count;

	object ICollection.SyncRoot => ((ICollection)items).SyncRoot;

	bool ICollection.IsSynchronized => ((ICollection)items).IsSynchronized;

	object? IList.this[int index] {
		get => this[index];
		set {
			CollectionArgument.AssertType<T>(value, nameof(value));
			this[index] = (T)value!;
		}
	}

	public T this[int index] {
		get => items[index];
		set {
			lock (lockObj) {
				var oldItem = items[index];
				items = items.SetItem(index, value);
				MaintainSetOnReplace(oldItem, value);
				observableCollection?.EnqueueReplace(index, value);
			}
		}
	}

	public void Add(T item) {
		lock (lockObj) {
			// v1.2.9：UseHashSet 语义下沉到源集合（B4A-03）——判重与添加在同一锁内完成，
			// 与视图层（AddItem 的 Set.Contains 守卫）行为一致；已存在时跳过（不产生 EnqueueAdd）
			if (itemSet != null && itemSet.Contains(item)) {
				return;
			}
			items = items.Add(item);
			itemSet?.Add(item);
			observableCollection?.EnqueueAdd(item);
		}
	}

	public void AddRange(params T[] items) {
		AddRange((IEnumerable<T>)items);
	}

	public void AddRange(IEnumerable<T> items) {
		lock (lockObj) {
			var count = this.items.Count;
			if (itemSet != null) {
				// v1.2.9：UseHashSet 语义下沉到源集合（B4A-03）——逐项锁内判重后批量添加：
				// 已在集合中或批内先出现过的副本被过滤（原实现 UI 线程也可批量加入重复路径条目）；
				// 与视图层 AddItems 的去重口径一致（同一 HashSet 比较器），源/视图不再分叉
				var toAdd = new List<T>();
				foreach (var item in items) {
					if (itemSet.Add(item)) {
						toAdd.Add(item);
					}
				}
				this.items = this.items.AddRange(toAdd);
			} else {
				this.items = this.items.AddRange(items);
			}
			observableCollection?.EnqueueAddRange(this.items.GetRange(count, this.items.Count - count));
		}
	}

	public bool ReplaceWhere(Predicate<T> predicate, T newItem) {
		lock (lockObj) {
			for (var i = 0; i < items.Count; i++) {
				if (predicate.Invoke(items[i])) {
					var oldItem = items[i];
					items = items.SetItem(i, newItem);
					MaintainSetOnReplace(oldItem, newItem);  // v1.2.9：源集合判重集合同步（B4A-03），口径同视图 ReplaceItem
					observableCollection?.EnqueueReplace(i, newItem);
					return true;
				}
			}
			return false;
		}
	}

	/// <summary>
	/// 源集合判重集合随"替换"同步（B4A-03）：旧项移出、新项加入，与视图层 ReplaceItem 的
	/// <c>Set.Remove(oldItem); Set.Add(item);</c> 完全同口径（含"新项与既有项相等时 HashSet 增删幂等"的行为），
	/// 保证源 itemSet 与视图 Set 逐步镜像、不再分叉
	/// </summary>
	private void MaintainSetOnReplace(T oldItem, T newItem) {
		if (itemSet == null) {
			return;
		}
		itemSet.Remove(oldItem);
		itemSet.Add(newItem);
	}

	/// <summary>
	/// 锁内原子"查重 + 添加"：谓词命中已有项时返回该项；否则调用 factory 生成新项、
	/// 添加后返回。专治"先无锁查重、再 Add"两段式在并发调用点（UI 线程与文件监视线程
	/// 同时添加同一个文件）下产生的重复条目——查重与添加必须在同一把锁内完成，
	/// 否则两线程都可能"查重通过"后各自添加，源列表出现两个相同路径的条目。
	/// 注意：factory 在锁内调用，只应做轻量对象构造，不得在内部回调本集合。
	/// </summary>
	public T AddIfNotExists(Predicate<T> predicate, Func<T> factory) {
		lock (lockObj) {
			foreach (var item in items) {
				if (predicate.Invoke(item)) {
					return item;
				}
			}
			var newItem = factory();
			// v1.2.9：源集合判重（B4A-03）——谓词未命中但存在"相等"（视图判重口径）既有项时
			// （如谓词只比较大小写无关路径、而相等符为区分大小写的完整路径），
			// 直接返回既有项，不再加入会被视图层 Set 吞掉的重复条目
			if (itemSet != null) {
				if (itemSet.TryGetValue(newItem, out var existing)) {
					return existing;
				}
				itemSet.Add(newItem);
			}
			items = items.Add(newItem);
			observableCollection?.EnqueueAdd(newItem);
			return newItem;
		}
	}

	/// <summary>
	/// v1.4.7（PF-010）：基于比较器索引（itemSet）的 O(1) 原子"查重 + 添加"。
	/// 与 <see cref="AddIfNotExists(Predicate{T}, Func{T})"/> 同语义，但把锁内 O(N) 谓词扫描换成 O(1) 哈希命中
	/// （watcher 每事件对 2 万项目录即省 2 万次 OrdinalIgnoreCase 比较）。
	/// 前置条件：构造时提供了 comparer 且 UseHashSet=true；否则退化为普通 Add。
	/// </summary>
	public T AddIfNotExists(T item) {
		lock (lockObj) {
			if (itemSet != null) {
				if (itemSet.TryGetValue(item, out var existing)) {
					return existing;
				}
				itemSet.Add(item);
			}
			items = items.Add(item);
			observableCollection?.EnqueueAdd(item);
			return item;
		}
	}

	/// <summary>
	/// v1.4.7（PF-010）：原子地把集合中的 oldItem 替换为 newItem（集合锁内定位，不再对每项执行谓词回调）。
	/// oldItem 已不在集合中（被 UI 线程先行移除等）时返回 false，调用方自行降级处理。
	/// </summary>
	public bool Replace(T oldItem, T newItem) {
		lock (lockObj) {
			var index = items.IndexOf(oldItem);
			if (index < 0) {
				return false;
			}
			items = items.SetItem(index, newItem);
			MaintainSetOnReplace(oldItem, newItem);
			observableCollection?.EnqueueReplace(index, newItem);
			return true;
		}
	}

	public void Clear() {
		lock (lockObj) {
			items = items.Clear();
			itemSet?.Clear();
			observableCollection?.EnqueueClear();
		}
	}

	public void Insert(int index, T item) {
		lock (lockObj) {
			// v1.2.9：与 Add 相同的源集合判重（B4A-03）——视图层 InsertItem 有 Set.Contains 守卫，
			// 源侧原无守卫会造成同样的源/视图分叉
			if (itemSet != null && itemSet.Contains(item)) {
				return;
			}
			// v1.4.7（F-010）：先 items.Insert（非法索引在这里抛 ArgumentOutOfRangeException，无副作用），
			// 成功后才加入 itemSet——原实现先 itemSet.Add 再 Insert，index 非法抛异常后 itemSet 残留该 item，
			// 之后 Add 被去重静默拦截（return），集合状态永久分叉
			items = items.Insert(index, item);
			itemSet?.Add(item);
			observableCollection?.EnqueueInsert(index, item);
		}
	}

	public bool Remove(T item) {
		lock (lockObj) {
			var newList = items.Remove(item);
			if (items != newList) {
				items = newList;
				itemSet?.Remove(item);
				observableCollection?.EnqueueRemove(item);
				return true;
			}

			return false;
		}
	}

	public void RemoveAt(int index) {
		lock (lockObj) {
			var oldItem = items[index];
			items = items.RemoveAt(index);
			itemSet?.Remove(oldItem);
			observableCollection?.EnqueueRemoveAt(index);
		}
	}

	public IEnumerator<T> GetEnumerator() {
		return items.GetEnumerator();
	}

	IEnumerator IEnumerable.GetEnumerator() {
		return GetEnumerator();
	}

	public int IndexOf(T item) {
		return items.IndexOf(item);
	}

	public bool Contains(T item) {
		return items.Contains(item);
	}

	public void CopyTo(T[] array, int arrayIndex) {
		items.CopyTo(array, arrayIndex);
	}

	int IList.Add(object? value) {
		CollectionArgument.AssertType<T>(value, nameof(value));
		var item = (T)value!;
		lock (lockObj) {
			// v1.2.9：与 Add 相同的源集合判重（B4A-03）
			if (itemSet != null && itemSet.Contains(item)) {
				return items.IndexOf(item);
			}
			var index = items.Count;
			items = items.Add(item);
			itemSet?.Add(item);
			observableCollection?.EnqueueAdd(item);
			return index;
		}
	}

	bool IList.Contains(object? value) {
		CollectionArgument.AssertType<T>(value, nameof(value));
		return Contains((T)value!);
	}

	void IList.Clear() {
		Clear();
	}

	int IList.IndexOf(object? value) {
		CollectionArgument.AssertType<T>(value, nameof(value));
		return IndexOf((T)value!);
	}

	void IList.Insert(int index, object? value) {
		CollectionArgument.AssertType<T>(value, nameof(value));
		Insert(index, (T)value!);
	}

	void IList.Remove(object? value) {
		CollectionArgument.AssertType<T>(value, nameof(value));
		Remove((T)value!);
	}

	void IList.RemoveAt(int index) {
		RemoveAt(index);
	}

	void ICollection.CopyTo(Array array, int index) {
		((ICollection)items).CopyTo(array, index);
	}
}
