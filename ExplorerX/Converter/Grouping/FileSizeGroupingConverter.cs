using System;
using System.Globalization;
using System.Windows.Data;

namespace ExplorerX.Converter.Grouping; 

internal class FileSizeGroupingConverter : IValueConverter {
	public static Lazy<FileSizeGroupingConverter> Instance { get; } = new(new FileSizeGroupingConverter());

	private FileSizeGroupingConverter() { }

	public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
		if (value is not long size) {
			return Strings.Resources.Unknown;
		}

		// v1.2.9：B4A-67 —— 0 字节单独措辞：原显示"空 (0 KB)"，但 0 字节不属于"0 KB 区间"，单位表述错误，
		// 改为直接用"空"资源。其余区间的英文单位后缀（如 "(16 KB - 1 MB)"）属整体 i18n 改造（需为每个区间
		// 设计资源键并联动资源维护），改动面大、价值与风险不匹配，此处保留并在清单中记录（采用的是最小方案）
		return size switch {
			< 0L => Strings.Resources.Unknown,
			0L => Strings.Resources.Empty,
			<= 16L * 1024 => Strings.Resources.Tiny + " (0 - 16 KB)",
			<= 1024L * 1024 => Strings.Resources.Small + " (16 KB - 1 MB)",
			<= 128L * 1024 * 1024 => Strings.Resources.Medium + " (1 - 128 MB)",
			<= 1024L * 1024 * 1024 => Strings.Resources.Large + " (128 MB - 1 GB)",
			<= 4L * 1024 * 1024 * 1024 => Strings.Resources.Huge + " (1 - 4 GB)",
			_ => Strings.Resources.Gigantic + " (>4 GB)"
		};
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
		throw new NotImplementedException();
	}
}