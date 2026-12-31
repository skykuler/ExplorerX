using System;

namespace ExplorerX.Converter;

/// <summary>
/// Equality2BooleanConverter / Equality2VisibilityConverter 的共享比较逻辑。
/// v1.2.9：B4A-66 —— 两个转换器原为逐行复制的私有 IsEqual/TryConvertToInt32（修一处必漏另一处），
/// 提取到本文件单一实现（internal 工具类，XAML 不直接引用，不影响两个转换器的既有用法）
/// </summary>
internal static class EqualityConverterHelper {
	/// <summary>
	/// 比较 value 与 parameter。
	/// 原 int 分支用 Convert.ToInt32(parameter)：参数不是数字时抛异常，绑定链上的异常会崩溃。
	/// 改为 TryParse 式解析，且保留对枚举参数的支持——XAML 中 ConverterParameter 大量使用
	/// {x:Static ...} 枚举值（如 ViewSortGroup.SortByName / PathType.Search），枚举需经 Convert.ToInt32 才能与 int 比较
	/// </summary>
	public static bool IsEqual(object? value, object? parameter) {
		return value switch {
			int i => TryConvertToInt32(parameter, out var p) && i == p,
			string s => s.Equals(parameter as string),
			// 静态 object.Equals：调用处已过滤 null/UnsetValue，这里用 null 安全的形式消除 CS8602（语义不变）
			_ => object.Equals(value, parameter)
		};
	}

	private static bool TryConvertToInt32(object? parameter, out int result) {
		switch (parameter) {
		case int i:
			result = i;
			return true;
		case string s:
			return int.TryParse(s, out result);
		case null:
			result = 0;
			return false;
		default:
			try {
				result = System.Convert.ToInt32(parameter);  // 枚举等 IConvertible 参数
				return true;
			} catch (Exception) {
				result = 0;
				return false;
			}
		}
	}
}
