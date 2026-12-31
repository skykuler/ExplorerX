using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace ExplorerX.Utils.Collections.Internals;

// From: https://github.com/meziantou/Meziantou.Framework
public abstract class ObservableCollectionBase<T> : INotifyCollectionChanged, INotifyPropertyChanged {
	public event NotifyCollectionChangedEventHandler? CollectionChanged;
	public event PropertyChangedEventHandler? PropertyChanged;

	private protected HashSet<T>? Set { get; }
	private protected List<T> Items { get; }

	protected ObservableCollectionBase(IList<T>? items, bool useHash)
		: this(items, useHash, null) {
	}

	/// <summary>v1.4.7（PF-010）：视图层去重集合可用与源集合相同的比较器（保持源/视图同一判重口径）</summary>
	protected ObservableCollectionBase(IList<T>? items, bool useHash, IEqualityComparer<T>? comparer) {
		if (items == null) {
			Items = new List<T>();
			if (useHash) {
				Set = new HashSet<T>(comparer);
			}
		} else {
			Items = new List<T>(items);
			if (useHash) {
				Set = new HashSet<T>(items, comparer);
			}
		}
	}

	/// <summary>
	/// 替换指定位置的元素（同时更新去重集合与新值）
	/// </summary>
	protected void ReplaceItem(int index, T item) {
		var oldItem = Items[index];
		Items[index] = item;
		if (Set != null) {
			Set.Remove(oldItem);
			Set.Add(item);
		}

		OnIndexerPropertyChanged();
		OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Replace, item, oldItem, index));
	}

	protected void InsertItem(int index, T item) {
		if (Set != null && Set.Contains(item)) {
			return;
		}
		// v1.4.7（F-010）：先 Items.Insert（非法索引在这里抛异常、无副作用），成功后才 Set.Add——
		// 原实现先 Set.Add 再 Insert，非法索引抛异常后 Set 残留该 item，后续 Add 被去重静默拦截（永久分叉）
		Items.Insert(index, item);
		Set?.Add(item);

		OnCountPropertyChanged();
		OnIndexerPropertyChanged();
		OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
	}

	protected void InsertItems(int index, ImmutableList<T> items) {
		if (Set == null) {
			foreach (var item in items) {
				Items.Insert(index, item);

				OnCountPropertyChanged();
				OnIndexerPropertyChanged();
				OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
				index++;  // 依次插入：index 递进，下一个元素插到刚插入项之后（否则顺序颠倒）
			}
		} else {
			foreach (var item in items.Where(item => !Set.Contains(item))) {
				Items.Insert(index, item);
				Set.Add(item);

				OnCountPropertyChanged();
				OnIndexerPropertyChanged();
				OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
				index++;
			}
		}
	}

	protected void AddItem(T item) {
		if (Set != null) {
			if (Set.Contains(item)) {
				return;
			}
			Set.Add(item);
		}
		var index = Items.Count;
		Items.Add(item);

		OnCountPropertyChanged();
		OnIndexerPropertyChanged();
		OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
	}

	/// <summary>
	/// 批量添加的一项阈值：超过该数量时改用一次 Reset 通知。
	/// 逐项通知对大目录（数千~数万文件）会触发数万次结构变更与虚拟化重算，
	/// 造成明显卡顿；Reset 通知让控件一次性重建（虚拟化下开销极小）。
	/// </summary>
	private const int ResetNotifyThreshold = 50;

	protected void AddItems(ImmutableList<T> items) {
		if (Set == null) {
			if (items.Count > ResetNotifyThreshold) {
				// 大批量：一次性添加 + 单次 Reset 通知
				Items.AddRange(items);
				OnCountPropertyChanged();
				OnIndexerPropertyChanged();
				OnCollectionChanged(EventArgsCache.ResetCollectionChanged);
				return;
			}
			foreach (var item in items) {
				var index = Items.Count;
				Items.Add(item);

				OnCountPropertyChanged();
				OnIndexerPropertyChanged();
				OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
			}
		} else {
			// v1.2.9：去 ToList（B4A-04）——原 `items.Where(...).ToList()` 先把过滤结果整体物化，
			// 此过程中 Set 尚未随本批更新，单批内重复项会全部通过过滤：Items 进两份、Set 只记一份，
			// 后续 Remove 使 Contains 失真（同批重复物化正确性问题的两个面之一）。
			// 改为"边枚举边判重"：过滤分支改为显式循环，副本在第二个出现时即被已更新的 Set 过滤。
			// 阈值的判据也从"去重后的数量"改为"批大小"（上界）：大批量时单次 Reset 通知本就按设计执行
			if (items.Count > ResetNotifyThreshold) {
				var addedAny = false;
				foreach (var item in items) {
					if (Set.Contains(item)) {
						continue;  // 已在集合中（含本批内先出现的副本）
					}
					Items.Add(item);
					Set.Add(item);
					addedAny = true;
				}
				if (addedAny) {
					OnCountPropertyChanged();
					OnIndexerPropertyChanged();
					OnCollectionChanged(EventArgsCache.ResetCollectionChanged);
				}
				return;
			}
			foreach (var item in items) {
				if (Set.Contains(item)) {
					continue;  // 批内/集合内去重（惰性判定，语义与旧 toAdd 过滤一致）
				}
				var index = Items.Count;
				Items.Add(item);
				Set.Add(item);

				OnCountPropertyChanged();
				OnIndexerPropertyChanged();
				OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
			}
		}
	}

	protected void RemoveItemAt(int index) {
		var item = Items[index];
		Items.RemoveAt(index);
		Set?.Remove(item);

		OnCountPropertyChanged();
		OnIndexerPropertyChanged();
		OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, item, index));
	}

	protected void RemoveItem(T item) {
		var index = Items.IndexOf(item);
		if (index < 0) {
			return;
		}

		Items.RemoveAt(index);
		Set?.Remove(item);

		OnCountPropertyChanged();
		OnIndexerPropertyChanged();
		OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, item, index));
	}

	protected void ClearItems() {
		Items.Clear();
		Set?.Clear();
		OnCountPropertyChanged();
		OnIndexerPropertyChanged();
		CollectionChanged?.Invoke(this, EventArgsCache.ResetCollectionChanged);
	}

	protected void Reset(ImmutableList<T> items) {
		Items.Clear();
		Items.AddRange(items);
		if (Set != null) {
			Set.Clear();
			foreach (var item in items) {
				Set.Add(item);
			}
		}
		// 补发 Count 通知：原实现只发了 Item[]（索引器）与 Reset，绑定 Count 的控件不会刷新
		OnCountPropertyChanged();
		OnIndexerPropertyChanged();
		OnCollectionChanged(EventArgsCache.ResetCollectionChanged);
	}

	private void OnCountPropertyChanged() => OnPropertyChanged(EventArgsCache.CountPropertyChanged);
	private void OnIndexerPropertyChanged() => OnPropertyChanged(EventArgsCache.IndexerPropertyChanged);

	protected void OnPropertyChanged(PropertyChangedEventArgs args) => PropertyChanged?.Invoke(this, args);
	protected void OnCollectionChanged(NotifyCollectionChangedEventArgs args) => CollectionChanged?.Invoke(this, args);
}
