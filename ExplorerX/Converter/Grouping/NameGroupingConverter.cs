using System;
using System.Globalization;
using System.Text;
using System.Windows.Data;

namespace ExplorerX.Converter.Grouping;

internal class NameGroupingConverter : IValueConverter {
	public static Lazy<NameGroupingConverter> Instance { get; } = new(new NameGroupingConverter());

	private NameGroupingConverter() { }

	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) {
		// 空文件名没有首字符：原实现 name[0] 会抛 IndexOutOfRangeException（绑定链上的异常会崩溃），
		// 与"非字符串"分支一致，归入"空"分组
		if (value is not string name || name.Length == 0) {
			return Strings.Resources.Empty;
		}
		var first = name[0];
		return first switch {
			>= 'a' and <= 'h' or >= 'A' and <= 'H' => "A - H",
			>= 'i' and <= 'p' or >= 'I' and <= 'P' => "I - P",
			>= 'q' and <= 'z' or >= 'Q' and <= 'Z' => "Q - Z",
			>= '0' and <= '9' => "0 - 9",
			< (char)33 or > (char)126 => GetPinYinChar(name[..1]),  // TODO: 多语言
			_ => "*"
		};
	}

	/// <summary>
	/// GBK 编码延迟获取：原实现在静态字段初始化时调用 GetEncoding("GBK")，
	/// 一旦代码页 Provider 未注册（Encoding.RegisterProvider 调用之前访问本类）
	/// 会抛 TypeInitializationException 让整个转换器不可用；改为延迟获取 + 失败兜底
	/// </summary>
	private static Encoding? gbk;

	private static Encoding? GetGbk() {
		if (gbk != null) {
			return gbk;
		}
		try {
			gbk = Encoding.GetEncoding("GBK");
		} catch (Exception) {
			return null;
		}
		return gbk;
	}

	public static string GetPinYinChar(string c) {
		var encoding = GetGbk();
		if (encoding == null) {
			return "*";  // 取不到 GBK 编码：退化为"其它"分组，不影响分组功能
		}
		var buf = encoding.GetBytes(c);
		if (buf.Length != 2) {
			return "*";
		}
		var index = buf[0] * 256 + buf[1];
		return index switch {
			>= 45217 and <= 48118 => "拼音 A - H",
			>= 48119 and <= 50905 => "拼音 J - P",
			>= 50906 and <= 55289 => "拼音 Q - Z",
			_ => "*"
		};
	}

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) {
		throw new InvalidOperationException();
	}
}
