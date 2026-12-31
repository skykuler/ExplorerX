using System;
using System.Collections.Generic;

namespace ExplorerX.Utils.Collections;

/// <summary>
/// 有容量上限的字典，当容量达到上限值，就会自动删除最早添加的项目。线程安全
/// </summary>
internal class LimitedDictionary<TKey, TValue> where TKey : notnull {
	private readonly Dictionary<TKey, TValue> dictionary;
	private readonly Queue<TKey> queue;
	private readonly int capacity;

	public LimitedDictionary(int capacity) {
		this.capacity = capacity;
		dictionary = new Dictionary<TKey, TValue>(capacity);
		queue = new Queue<TKey>(capacity);
	}

	/// <summary>
	/// 添加新项，总是会成功
	/// </summary>
	/// <param name="key"></param>
	/// <param name="value"></param>
	public void Add(TKey key, TValue value) {
		lock (dictionary) {
			AddCore(key, value);
		}
	}

	/// <summary>
	/// 原子地"获取或添加"：工厂在锁内执行，保证同一个 key 的并发调用只会构建一次。
	/// 调用方原先用"TryGetValue → 构建 → Add"组合，两步之间没有锁保护：
	/// 并发时会重复构建（如重复创建 COM 对象）并相互覆盖
	/// </summary>
	/// <param name="key"></param>
	/// <param name="factory">key 不存在时的构建工厂（在锁内执行，不能回调本字典以免死锁）</param>
	/// <returns>已存在或刚构建的值</returns>
	public TValue GetOrAdd(TKey key, Func<TKey, TValue> factory) {
		lock (dictionary) {
			if (dictionary.TryGetValue(key, out var value)) {
				return value;
			}
			var created = factory(key);
			AddCore(key, created);
			return created;
		}
	}

	public bool TryGetValue(TKey key, out TValue? value) {
		lock (dictionary) {
			return dictionary.TryGetValue(key, out value);
		}
	}

	/// <summary>
	/// 添加/覆盖的实际实现。必须在持有 <see cref="dictionary"/> 锁时调用
	/// </summary>
	private void AddCore(TKey key, TValue value) {
		if (dictionary.ContainsKey(key)) {
			dictionary[key] = value;
		} else {
			if (queue.Count == capacity) {
				dictionary.Remove(queue.Dequeue());
			}
			queue.Enqueue(key);
			dictionary.Add(key, value);
		}
	}
}
