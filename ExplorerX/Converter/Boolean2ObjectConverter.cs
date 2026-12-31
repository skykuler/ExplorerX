using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ExplorerX.Converter; 

public class Boolean2ObjectConverter : DependencyObject, IValueConverter {
	public static readonly DependencyProperty TrueValueProperty = DependencyProperty.Register(
		nameof(TrueValue), typeof(object), typeof(Boolean2ObjectConverter), new PropertyMetadata(default(object)));

	public object TrueValue {
		get => GetValue(TrueValueProperty);
		set => SetValue(TrueValueProperty, value);
	}

	public static readonly DependencyProperty FalseValueProperty = DependencyProperty.Register(
		nameof(FalseValue), typeof(object), typeof(Boolean2ObjectConverter), new PropertyMetadata(default(object)));

	public object FalseValue {
		get => GetValue(FalseValueProperty);
		set => SetValue(FalseValueProperty, value);
	}

	public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) {
		return value is true ? TrueValue : FalseValue;
	}

	public object? ConvertBack(object? value, Type targetType, object parameter, CultureInfo culture) {
		// v1.2.9：B4A-62 —— 原实现对 null 返回 null：目标值缺失时向 bool 源写回 null 会报绑定错误，
		// 且无法区分"未设置"与"False"。与同组 Equality2* 对齐返回 Binding.DoNothing（不写回源）；
		// 非 null 值保持原有映射（与 TrueValue 比较）
		if (value == null || value == DependencyProperty.UnsetValue) {
			return Binding.DoNothing;
		}
		return value.Equals(TrueValue);
	}
}