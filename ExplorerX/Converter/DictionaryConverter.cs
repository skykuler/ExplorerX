using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace ExplorerX.Converter;

public class DependencyKeyValuePair : DependencyObject {
	public object Key { get; set; } = null!;

	public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
		nameof(Value), typeof(object), typeof(DependencyKeyValuePair), new PropertyMetadata(default(object)));

	public object Value {
		get => GetValue(ValueProperty);
		set => SetValue(ValueProperty, value);
	}
}

/// <summary>
/// 将一组键值对转换
/// </summary>
public class DictionaryConverter : IValueConverter {
	public ObservableCollection<DependencyKeyValuePair> Items { get; } = new();

	private readonly Dictionary<object, DependencyKeyValuePair> dictionary = new();

	public DictionaryConverter() {
		Items.CollectionChanged += (_, e) => {
			if (e.OldItems != null) {
				foreach (DependencyKeyValuePair oldItem in e.OldItems) {
					// v1.2.9：B4A-63 —— 移除前确认无同 Key 残留：XAML 重复配置同一 Key 时（索引器语义"后写覆盖"），
					// 原实现无条件 Remove 会把仍由字典指向的存活 pair 一并删掉，后续查找静默失效。
					// 现在仅当被移除的就是当前映射时才处理，并回退到 Items 中剩余的同 Key pair（取最右，与索引器写入顺序一致）
					if (dictionary.TryGetValue(oldItem.Key, out var current) && ReferenceEquals(current, oldItem)) {
						var replacement = Items.LastOrDefault(i => Equals(i.Key, oldItem.Key));
						if (replacement != null) {
							dictionary[oldItem.Key] = replacement;
						} else {
							dictionary.Remove(oldItem.Key);
						}
					}
				}
			}
			if (e.NewItems != null) {
				foreach (DependencyKeyValuePair newItem in e.NewItems) {
					// 用索引器赋值而非 Add：重复键（XAML 中重复配置同一 Key）在原实现会抛
					// ArgumentException，导致整个资源字典初始化失败；索引器语义为"后写覆盖"
					dictionary[newItem.Key] = newItem;
				}
			}
		};
	}

	public object? Convert(object? value, Type targetType, object parameter, CultureInfo culture) {
		if (value == null) {
			return null;
		}
		if (dictionary.TryGetValue(value, out var kv)) {
			return kv.Value;
		}
		return null;
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
		throw new InvalidOperationException();
	}
}