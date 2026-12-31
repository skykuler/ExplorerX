using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ExplorerX.Converter; 

internal class FileDateTime2StringConverter : IValueConverter {
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo? culture) {
		// 原实现直接强转 (DateTime)value：绑定初始化传入 null/UnsetValue 或数据源类型不符时抛异常
		if (value is not DateTime dt) {
			return DependencyProperty.UnsetValue;
		}
		if (dt == DateTime.MaxValue) {
			return string.Empty;
		}
		// 使用绑定系统传入的 culture（为空时回退当前区域）：
		// 原实现硬编码 CurrentUICulture，忽略了调用方（如 XAML 指定 Language）的区域设置
		return dt.ToString(culture ?? CultureInfo.CurrentCulture);
	}

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) {
		throw new NotImplementedException();
	}
}
