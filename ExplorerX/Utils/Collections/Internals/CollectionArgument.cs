using System;

namespace ExplorerX.Utils.Collections.Internals;

/// <summary>
/// 集合实现共用的参数校验（v1.4.7 PF-044：合并 ConcurrentObservableCollection / DispatchedObservableCollection 两份 AssertType）。
/// </summary>
internal static class CollectionArgument {
	/// <summary>元素类型不匹配时抛出 ArgumentException（null 视为合法：集合允许 null 元素）</summary>
	public static void AssertType<T>(object? value, string argumentName) {
		if (value is null or T) {
			return;
		}

		throw new ArgumentException($"value must be of type '{typeof(T).FullName}'", argumentName);
	}
}
