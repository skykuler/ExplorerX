// v1.2.9：B4A-65 —— 本文件名（FileViewItemDetailsConverter）与内容不符：实际含 4 个独立的
// IValueConverter（SelectedItemsCount2Text / ItemsCount2Text / FileListViewItemDetails0 / FileListViewItemDetails1）。
// 按类拆文件价值低（XAML 以 x:Key 引用转换器实例，与文件名无关；拆分需同步核对多处资源引用），
// 故仅在此说明，不做拆分。
using System;
using System.Globalization;
using System.Windows.Data;
using ExplorerX.Models;
using ExplorerX.Utils;
using HandyControl.Tools.Converter;

namespace ExplorerX.Converter;

internal class SelectedItemsCount2TextConverter : IValueConverter {
	public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) {
		if (value is int i and > 0) {
			// v1.2.9：B4A-64 —— WPF 在部分调用路径（绑定初始化等）传入 null culture，统一回退 CurrentCulture；
			// 显式传入避免使用 string.Format 的当前区域隐式行为（与 FileDateTime2StringConverter 的处理对齐）
			return string.Format(culture ?? CultureInfo.CurrentCulture, "Selected...Items".L(), i);
		}
		return null;
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
		throw new InvalidOperationException();
	}
}

internal class ItemsCount2TextConverter : IValueConverter {
	public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) {
		if (value is int i) {
			if (i > 1) {
				return string.Format(culture ?? CultureInfo.CurrentCulture, "...Items".L(), i);
			}
			return string.Format(culture ?? CultureInfo.CurrentCulture, "...Item".L(), i);
		}
		return null;
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
		throw new InvalidOperationException();
	}
}

internal class FileListViewItemDetails0Converter : IValueConverter {
	public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
		switch (value) {
		case DiskDriveItem ddi:
			if (ddi.Drive.IsReady) {
				return ddi.Drive.DriveFormat;
			}
			return string.Empty;
		case FileSystemItem fsi:
			// v1.2.9：B4A-64 —— DateTime 格式化显式传 culture（原隐式使用当前区域）
			return "DateModified".L() + ":".L() + fsi.DateModified.ToString(culture ?? CultureInfo.CurrentCulture);
		default:
			return string.Empty;
		}
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
		throw new InvalidOperationException();
	}
}

internal class FileListViewItemDetails1Converter : IValueConverter {
	/// <summary>
	/// "无大小"哨兵值：文件夹与未就绪驱动器的 FileSize 为 -1 时不显示大小文本。
	/// v1.2.9：B4A-64 —— 原为字面量 -1
	/// </summary>
	private const long NoFileSize = -1;

	public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
		switch (value) {
		case DiskDriveItem ddi:
			if (ddi.Drive.IsReady) {
				return string.Format(culture ?? CultureInfo.CurrentCulture, "...FreeOf...".L(), Long2FileSizeConverter.StaticConvert(ddi.FreeSpace), Long2FileSizeConverter.StaticConvert(ddi.TotalSpace));
			}
			return string.Empty;
		case FileListViewItem flv:
			return flv.FileSize == NoFileSize ? string.Empty : "FileSize".L() + ":".L() + Long2FileSizeConverter.StaticConvert(flv.FileSize);
		default:
			return string.Empty;
		}
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
		throw new InvalidOperationException();
	}
}
