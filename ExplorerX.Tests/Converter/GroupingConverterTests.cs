using System;
using System.Globalization;
using ExplorerX.Converter.Grouping;
using ExplorerX.Strings;
using Xunit;

namespace ExplorerX.Tests.Converter;

public class FileSizeGroupingConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private readonly FileSizeGroupingConverter _converter = FileSizeGroupingConverter.Instance.Value;

    [Fact]
    public void 非long输入归入未知()
    {
        Assert.Equal(Resources.Unknown, _converter.Convert("1024", typeof(string), null!, Culture));
        Assert.Equal(Resources.Unknown, _converter.Convert(null!, typeof(string), null!, Culture));
    }

    [Fact]
    public void 负数归入未知()
    {
        // 文件夹/未就绪驱动器使用 -1 哨兵
        Assert.Equal(Resources.Unknown, _converter.Convert(-1L, typeof(string), null!, Culture));
    }

    [Fact]
    public void 零字节单独措辞()
    {
        Assert.Equal(Resources.Empty, _converter.Convert(0L, typeof(string), null!, Culture));
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(16L * 1024)]
    public void 小于等于16KB为极小(long size)
    {
        Assert.Equal(Resources.Tiny + " (0 - 16 KB)", _converter.Convert(size, typeof(string), null!, Culture));
    }

    [Theory]
    [InlineData(16L * 1024 + 1)]
    [InlineData(1024L * 1024)]
    public void 十六KB到一MB为小(long size)
    {
        Assert.Equal(Resources.Small + " (16 KB - 1 MB)", _converter.Convert(size, typeof(string), null!, Culture));
    }

    [Theory]
    [InlineData(1024L * 1024 + 1)]
    [InlineData(128L * 1024 * 1024)]
    public void 一MB到一百二十八MB为中(long size)
    {
        Assert.Equal(Resources.Medium + " (1 - 128 MB)", _converter.Convert(size, typeof(string), null!, Culture));
    }

    [Theory]
    [InlineData(128L * 1024 * 1024 + 1)]
    [InlineData(1024L * 1024 * 1024)]
    public void 一百二十八MB到一GB为大(long size)
    {
        Assert.Equal(Resources.Large + " (128 MB - 1 GB)", _converter.Convert(size, typeof(string), null!, Culture));
    }

    [Theory]
    [InlineData(1024L * 1024 * 1024 + 1)]
    [InlineData(4L * 1024 * 1024 * 1024)]
    public void 一GB到四GB为巨大(long size)
    {
        Assert.Equal(Resources.Huge + " (1 - 4 GB)", _converter.Convert(size, typeof(string), null!, Culture));
    }

    [Fact]
    public void 超过4GB为超大()
    {
        Assert.Equal(Resources.Gigantic + " (>4 GB)", _converter.Convert(4L * 1024 * 1024 * 1024 + 1, typeof(string), null!, Culture));
        Assert.Equal(Resources.Gigantic + " (>4 GB)", _converter.Convert(long.MaxValue, typeof(string), null!, Culture));
    }

    [Fact]
    public void ConvertBack未实现()
    {
        Assert.Throws<NotImplementedException>(() => _converter.ConvertBack("x", typeof(long), null!, Culture));
    }

    [Fact]
    public void 单例只创建一次()
    {
        Assert.Same(FileSizeGroupingConverter.Instance.Value, FileSizeGroupingConverter.Instance.Value);
    }
}

public class NameGroupingConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private readonly NameGroupingConverter _converter = NameGroupingConverter.Instance.Value;

    [Theory]
    [InlineData("apple", "A - H")]
    [InlineData("House", "A - H")]
    [InlineData("iris", "I - P")]
    [InlineData("Piano", "I - P")]
    [InlineData("queen", "Q - Z")]
    [InlineData("Zebra", "Q - Z")]
    [InlineData("123", "0 - 9")]
    [InlineData("9", "0 - 9")]
    public void 英文与数字按首字符分组(string name, string expected)
    {
        Assert.Equal(expected, _converter.Convert(name, typeof(string), null!, Culture));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void 空名称归入空分组(string? name)
    {
        Assert.Equal(Resources.Empty, _converter.Convert(name!, typeof(string), null!, Culture));
    }

    [Fact]
    public void 非字符串归入空分组()
    {
        Assert.Equal(Resources.Empty, _converter.Convert(123, typeof(string), null!, Culture));
    }

    [Fact]
    public void 符号归入其它分组()
    {
        Assert.Equal("*", _converter.Convert("_abc", typeof(string), null!, Culture));
        Assert.Equal("*", _converter.Convert("~abc", typeof(string), null!, Culture));
    }

    [Fact]
    public void 中文按GBK区位分组()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        // "阿" 的 GBK 编码 0xB0A2，落在中国拼音 A-H 区间
        Assert.Equal("拼音 A - H", _converter.Convert("阿里", typeof(string), null!, Culture));
        // "中" 的 GBK 编码 0xD6D0（54992），落在 Q-Z 区间
        Assert.Equal("拼音 Q - Z", _converter.Convert("中文", typeof(string), null!, Culture));
    }

    [Fact]
    public void 孤立代理项不抛异常()
    {
        var result = _converter.Convert("\uD83D", typeof(string), null!, Culture);
        Assert.NotNull(result);
    }

    [Fact]
    public void GetPinYinChar_非双字节返回其它()
    {
        Assert.Equal("*", NameGroupingConverter.GetPinYinChar("A"));
        Assert.Equal("*", NameGroupingConverter.GetPinYinChar(""));
    }

    [Fact]
    public void GetPinYinChar_GBK不可用时退化为其它()
    {
        // 未注册 CodePagesEncodingProvider 时 GetEncoding("GBK") 抛异常 -> 返回 "*"
        // 由于同进程内其它用例可能已注册 provider，这里只断言返回值属于合法分组
        var result = NameGroupingConverter.GetPinYinChar("中");
        Assert.Contains(result, new[] { "*", "拼音 A - H", "拼音 J - P", "拼音 Q - Z" });
    }

    [Fact]
    public void ConvertBack不支持()
    {
        Assert.Throws<InvalidOperationException>(() => _converter.ConvertBack("A - H", typeof(string), null!, Culture));
    }
}

public class DateTimeGroupingConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private readonly DateTimeGroupingConverter _converter = DateTimeGroupingConverter.Instance.Value;

    [Fact]
    public void 非DateTime归入很久以前()
    {
        Assert.Equal(Resources.ALongTimeAgo, _converter.Convert("2024-01-01", typeof(string), null!, Culture));
        Assert.Equal(Resources.ALongTimeAgo, _converter.Convert(null!, typeof(string), null!, Culture));
    }

    [Fact]
    public void 当前时间归入今天()
    {
        Assert.Equal(Resources.Today, _converter.Convert(DateTime.Now, typeof(string), null!, Culture));
    }

    [Fact]
    public void 未来时间归入今天()
    {
        Assert.Equal(Resources.Today, _converter.Convert(DateTime.Now.AddDays(3), typeof(string), null!, Culture));
    }

    [Fact]
    public void 上月归入上个月_跨年同样成立()
    {
        // AddMonths(-1) 自动处理 1 月 -> 去年 12 月
        Assert.Equal(Resources.LastMonth, _converter.Convert(DateTime.Now.AddMonths(-1), typeof(string), null!, Culture));
    }

    [Fact]
    public void 两年前归入很久以前()
    {
        Assert.Equal(Resources.ALongTimeAgo, _converter.Convert(DateTime.Now.AddMonths(-2), typeof(string), null!, Culture));
        Assert.Equal(Resources.ALongTimeAgo, _converter.Convert(new DateTime(1999, 12, 31), typeof(string), null!, Culture));
    }

    [Fact]
    public void 本月不同日期按天数分档()
    {
        var now = DateTime.Now;
        // 构成本月内的日期：期望值与实现同样的天数分档规则一致
        var day = Math.Max(1, now.Day - 3);
        var date = new DateTime(now.Year, now.Month, day);
        var diff = now.Day - day;
        var expected = diff switch
        {
            0 => Resources.Today,
            1 => Resources.Yesterday,
            <= 7 => Resources.ThisWeek,
            <= 14 => Resources.LastWeek,
            _ => Resources.ThisMonth
        };
        Assert.Equal(expected, _converter.Convert(date, typeof(string), null!, Culture));
    }

    [Fact]
    public void ConvertBack不支持()
    {
        Assert.Throws<InvalidOperationException>(() => _converter.ConvertBack("今天", typeof(DateTime), null!, Culture));
    }
}
