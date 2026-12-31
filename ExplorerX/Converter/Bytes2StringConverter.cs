using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ExplorerX.Utils;

namespace ExplorerX.Converter; 

/// <summary>
/// 将字节数转换成易读的形式
/// </summary>
internal class Bytes2StringConverter : IValueConverter {
	public object? Convert(object? value, Type targetType, object parameter, CultureInfo culture) {
		// v1.2.9：B4A-69 —— 非 long/int 输入原返回 null（把目标刷成空值），
		// 改为 DependencyProperty.UnsetValue：与同组转换器语义统一，绑定回退默认值/回退值而非写入 null
		return value switch {
			long l => FileUtils.FormatByteSize(l),
			int i => FileUtils.FormatByteSize(i),
			_ => DependencyProperty.UnsetValue
		};
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
		throw new NotImplementedException();
	}
}