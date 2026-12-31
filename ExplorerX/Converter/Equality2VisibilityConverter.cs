using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ExplorerX.Converter; 

internal class Equality2VisibilityConverter : IValueConverter {
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) {
		// 绑定初始化/数据源切换时会传入 null 或 UnsetValue：返回 UnsetValue 让绑定保持默认值
		if (value == null || value == DependencyProperty.UnsetValue) {
			return DependencyProperty.UnsetValue;
		}
		// v1.2.9：B4A-66 —— 比较逻辑提取到 EqualityConverterHelper（与 Equality2BooleanConverter 共用，杜绝复制粘贴漂移）
		return EqualityConverterHelper.IsEqual(value, parameter) ? Visibility.Visible : Visibility.Collapsed;
	}

	/// <summary>
	/// 原实现抛 NotSupportedException：单向绑定不会走到这里，但一旦被改成双向绑定就会崩溃；
	/// DoNothing 表示"不写回源"，安全无副作用
	/// </summary>
	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
