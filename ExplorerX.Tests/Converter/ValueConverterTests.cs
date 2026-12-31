using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ExplorerX.Converter;
using ExplorerX.Models;
using ExplorerX.Models.Enums;
using ExplorerX.Tests.Infrastructure;
using Xunit;

namespace ExplorerX.Tests.Converter;

public class Bytes2StringConverterTests
{
    private readonly Bytes2StringConverter _converter = new();
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Fact]
    public void long输入按可读大小输出()
    {
        Assert.Equal("1.0 KB", _converter.Convert(1024L, typeof(string), null!, Culture));
    }

    [Fact]
    public void int输入按可读大小输出()
    {
        Assert.Equal("1.0 KB", _converter.Convert(1024, typeof(string), null!, Culture));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1024")]
    [InlineData(1.5)]
    public void 不支持的类型返回UnsetValue(object? value)
    {
        Assert.Same(DependencyProperty.UnsetValue, _converter.Convert(value, typeof(string), null!, Culture));
    }

    [Fact]
    public void ConvertBack未实现()
    {
        Assert.Throws<NotImplementedException>(() => _converter.ConvertBack("1 KB", typeof(long), null!, Culture));
    }
}

public class EqualityConverterTests
{
    private readonly Equality2BooleanConverter _boolean = new();
    private readonly Equality2VisibilityConverter _visibility = new();
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(null)]
    public void 布尔转换器_null与UnsetValue返回UnsetValue(object? value)
    {
        Assert.Same(DependencyProperty.UnsetValue, _boolean.Convert(value, typeof(bool), "1", Culture));
        Assert.Same(DependencyProperty.UnsetValue, _boolean.Convert(DependencyProperty.UnsetValue, typeof(bool), "1", Culture));
    }

    [Fact]
    public void 可见性转换器_null与UnsetValue返回UnsetValue()
    {
        Assert.Same(DependencyProperty.UnsetValue, _visibility.Convert(null, typeof(Visibility), "1", Culture));
        Assert.Same(DependencyProperty.UnsetValue, _visibility.Convert(DependencyProperty.UnsetValue, typeof(Visibility), "1", Culture));
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, "1", true)]
    [InlineData(0, "0", true)]
    [InlineData(1, 2, false)]
    [InlineData(1, null, false)]
    [InlineData(1, "abc", false)]
    [InlineData(-1, "-1", true)]
    public void 整数与参数比较(int value, object? parameter, bool expected)
    {
        Assert.Equal(expected, _boolean.Convert(value, typeof(bool), parameter, Culture));
    }

    [Fact]
    public void 整数与枚举参数比较()
    {
        // XAML 里 ConverterParameter 大量使用 {x:Static 枚举}
        Assert.True((bool)_boolean.Convert(128, typeof(bool), ViewSortGroup.SortByName, Culture));
        Assert.False((bool)_boolean.Convert(1, typeof(bool), ViewSortGroup.SortByName, Culture));
    }

    [Theory]
    [InlineData("abc", "abc", true)]
    [InlineData("abc", "ABC", false)]
    [InlineData("abc", null, false)]
    [InlineData("", "", true)]
    public void 字符串比较区分大小写(string value, object? parameter, bool expected)
    {
        Assert.Equal(expected, _boolean.Convert(value, typeof(bool), parameter, Culture));
    }

    [Fact]
    public void 其它类型走对象相等()
    {
        Assert.True((bool)_boolean.Convert(true, typeof(bool), true, Culture));
        Assert.False((bool)_boolean.Convert(true, typeof(bool), false, Culture));
        Assert.True((bool)_boolean.Convert(DayOfWeek.Monday, typeof(bool), DayOfWeek.Monday, Culture));
    }

    [Fact]
    public void 可见性转换器_相等显示否则折叠()
    {
        Assert.Equal(Visibility.Visible, _visibility.Convert(1, typeof(Visibility), "1", Culture));
        Assert.Equal(Visibility.Collapsed, _visibility.Convert(1, typeof(Visibility), "2", Culture));
        Assert.Equal(Visibility.Visible, _visibility.Convert("a", typeof(Visibility), "a", Culture));
    }

    [Fact]
    public void 两个转换器的ConvertBack都不写回源()
    {
        Assert.Same(Binding.DoNothing, _boolean.ConvertBack(true, typeof(object), null, Culture));
        Assert.Same(Binding.DoNothing, _visibility.ConvertBack(Visibility.Visible, typeof(object), null, Culture));
    }

    [Fact]
    public void 辅助类_非数字参数安全失败()
    {
        Assert.False(EqualityConverterHelper.IsEqual(1, new object()));
        Assert.True(EqualityConverterHelper.IsEqual(2, 1.5));    // double 经 Convert.ToInt32 银行家舍入 -> 2
    }
}

public class FileDateTime2StringConverterTests
{
    private readonly FileDateTime2StringConverter _converter = new();

    [Fact]
    public void 非DateTime返回UnsetValue()
    {
        Assert.Same(DependencyProperty.UnsetValue, _converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Same(DependencyProperty.UnsetValue, _converter.Convert("2024-01-01", typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Same(DependencyProperty.UnsetValue, _converter.Convert(DependencyProperty.UnsetValue, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void DateTimeMaxValue返回空串()
    {
        Assert.Equal(string.Empty, _converter.Convert(DateTime.MaxValue, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void 使用传入的区域格式化()
    {
        var dt = new DateTime(2024, 3, 4, 5, 6, 7);
        var zh = new CultureInfo("zh-CN");
        Assert.Equal(dt.ToString(zh), _converter.Convert(dt, typeof(string), null, zh));
    }

    [Fact]
    public void culture为null时回退当前区域()
    {
        var dt = new DateTime(2024, 3, 4, 5, 6, 7);
        Assert.Equal(dt.ToString(CultureInfo.CurrentCulture), _converter.Convert(dt, typeof(string), null, null));
    }

    [Fact]
    public void ConvertBack未实现()
    {
        Assert.Throws<NotImplementedException>(() => _converter.ConvertBack("x", typeof(DateTime), null, CultureInfo.InvariantCulture));
    }
}

public class SimpleValueConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(-1, true)]
    public void Int2Boolean(int value, bool expected)
    {
        Assert.Equal(expected, new Int2BooleanConverter().Convert(value, typeof(bool), null!, Culture));
    }

    [Theory]
    [InlineData("1")]
    [InlineData(null)]
    public void Int2Boolean_非整数返回false(object? value)
    {
        Assert.Equal(false, new Int2BooleanConverter().Convert(value!, typeof(bool), null!, Culture));
    }

    [Theory]
    [InlineData(0, Visibility.Collapsed)]
    [InlineData(1, Visibility.Visible)]
    [InlineData(-5, Visibility.Visible)]
    public void Int2Visibility(int value, Visibility expected)
    {
        Assert.Equal(expected, new Int2VisibilityConverter().Convert(value, typeof(Visibility), null!, Culture));
    }

    [Fact]
    public void Int2Visibility_非整数折叠()
    {
        Assert.Equal(Visibility.Collapsed, new Int2VisibilityConverter().Convert("x", typeof(Visibility), null!, Culture));
        Assert.Equal(Visibility.Collapsed, new Int2VisibilityConverter().Convert(null!, typeof(Visibility), null!, Culture));
    }

    [Fact]
    public void Int转换器ConvertBack未实现()
    {
        Assert.Throws<NotImplementedException>(() => new Int2BooleanConverter().ConvertBack(true, typeof(int), null!, Culture));
        Assert.Throws<NotImplementedException>(() => new Int2VisibilityConverter().ConvertBack(Visibility.Visible, typeof(int), null!, Culture));
    }

    [Fact]
    public void Object2Object_null取Object1否则Object2()
    {
        var converter = new Object2ObjectConverter { Object1 = "empty", Object2 = "filled" };
        Assert.Equal("empty", converter.Convert(null, typeof(object), null!, Culture));
        Assert.Equal("filled", converter.Convert(0, typeof(object), null!, Culture));
        Assert.Equal("filled", converter.Convert("x", typeof(object), null!, Culture));
        Assert.Throws<NotSupportedException>(() => converter.ConvertBack("x", typeof(object), null!, Culture));
    }

    [Fact]
    public void MultiBoolean_任一为true即显示()
    {
        var converter = new MultiBoolean2VisibilityConverter();
        Assert.Equal(Visibility.Visible, converter.Convert(new object[] { false, true }, typeof(Visibility), null!, Culture));
        Assert.Equal(Visibility.Collapsed, converter.Convert(new object[] { false, false }, typeof(Visibility), null!, Culture));
        Assert.Equal(Visibility.Collapsed, converter.Convert(Array.Empty<object>(), typeof(Visibility), null!, Culture));
        Assert.Throws<NotSupportedException>(() => converter.ConvertBack(Visibility.Visible, Array.Empty<Type>(), null!, Culture));
    }
}

internal sealed class TestFilterable : IFilterable
{
    public bool Result { get; set; }

    public bool Filter(string filter) => Result;
}

public class StringFilter2VisibilityConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Fact]
    public void 未设置过滤串时始终显示()
    {
        var converter = new StringFilter2VisibilityConverter();
        Assert.Equal(Visibility.Visible, converter.Convert(new object(), typeof(Visibility), null!, Culture));
    }

    [Fact]
    public void 值不可过滤时显示()
    {
        var converter = new StringFilter2VisibilityConverter { FilterString = "abc" };
        Assert.Equal(Visibility.Visible, converter.Convert("not filterable", typeof(Visibility), null!, Culture));
    }

    [Fact]
    public void 按Filter结果显示()
    {
        var converter = new StringFilter2VisibilityConverter { FilterString = "abc" };
        Assert.Equal(Visibility.Visible, converter.Convert(new TestFilterable { Result = true }, typeof(Visibility), null!, Culture));
        Assert.Equal(Visibility.Collapsed, converter.Convert(new TestFilterable { Result = false }, typeof(Visibility), null!, Culture));
    }

    [Fact]
    public void ConvertBack不支持()
    {
        Assert.Throws<NotSupportedException>(() =>
            new StringFilter2VisibilityConverter().ConvertBack(Visibility.Visible, typeof(string), null!, Culture));
    }
}

public class DictionaryConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Fact]
    public void 空字典返回null()
    {
        Assert.Null(new DictionaryConverter().Convert("a", typeof(object), null!, Culture));
    }

    [Fact]
    public void null键返回null()
    {
        Assert.Null(new DictionaryConverter().Convert(null, typeof(object), null!, Culture));
    }

    [Fact]
    public void 键值映射()
    {
        var converter = new DictionaryConverter();
        converter.Items.Add(new DependencyKeyValuePair { Key = 1, Value = "one" });
        converter.Items.Add(new DependencyKeyValuePair { Key = 2, Value = "two" });

        Assert.Equal("one", converter.Convert(1, typeof(object), null!, Culture));
        Assert.Equal("two", converter.Convert(2, typeof(object), null!, Culture));
        Assert.Null(converter.Convert(3, typeof(object), null!, Culture));
    }

    [Fact]
    public void 重复键后者覆盖()
    {
        var converter = new DictionaryConverter();
        converter.Items.Add(new DependencyKeyValuePair { Key = 1, Value = "first" });
        converter.Items.Add(new DependencyKeyValuePair { Key = 1, Value = "second" });

        Assert.Equal("second", converter.Convert(1, typeof(object), null!, Culture));
    }

    [Fact]
    public void 移除后回退到剩余同键项()
    {
        var converter = new DictionaryConverter();
        var first = new DependencyKeyValuePair { Key = 1, Value = "first" };
        var second = new DependencyKeyValuePair { Key = 1, Value = "second" };
        converter.Items.Add(first);
        converter.Items.Add(second);
        Assert.Equal("second", converter.Convert(1, typeof(object), null!, Culture));

        converter.Items.Remove(second);
        Assert.Equal("first", converter.Convert(1, typeof(object), null!, Culture));

        converter.Items.Remove(first);
        Assert.Null(converter.Convert(1, typeof(object), null!, Culture));
    }

    [Fact]
    public void ConvertBack不支持的路径抛异常()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new DictionaryConverter().ConvertBack("x", typeof(object), null!, Culture));
    }
}

public class Boolean2ObjectConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Fact]
    public void true与false分别取配置值()
    {
        var converter = new Boolean2ObjectConverter { TrueValue = "yes", FalseValue = "no" };
        Assert.Equal("yes", converter.Convert(true, typeof(object), null!, Culture));
        Assert.Equal("no", converter.Convert(false, typeof(object), null!, Culture));
    }

    [Fact]
    public void 非bool一律取FalseValue()
    {
        var converter = new Boolean2ObjectConverter { TrueValue = "yes", FalseValue = "no" };
        Assert.Equal("no", converter.Convert(null, typeof(object), null!, Culture));
        Assert.Equal("no", converter.Convert("true", typeof(object), null!, Culture));
        Assert.Equal("no", converter.Convert(1, typeof(object), null!, Culture));
    }

    [Fact]
    public void ConvertBack_null与UnsetValue不写回()
    {
        var converter = new Boolean2ObjectConverter { TrueValue = "yes", FalseValue = "no" };
        Assert.Same(Binding.DoNothing, converter.ConvertBack(null, typeof(bool), null!, Culture));
        Assert.Same(Binding.DoNothing, converter.ConvertBack(DependencyProperty.UnsetValue, typeof(bool), null!, Culture));
    }

    [Fact]
    public void ConvertBack_与TrueValue比较()
    {
        var converter = new Boolean2ObjectConverter { TrueValue = "yes", FalseValue = "no" };
        Assert.Equal(true, converter.ConvertBack("yes", typeof(bool), null!, Culture));
        Assert.Equal(false, converter.ConvertBack("no", typeof(bool), null!, Culture));
    }
}

public class ListItemDetailConverterTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void 选中数量非正返回null(int count)
    {
        Assert.Null(new SelectedItemsCount2TextConverter().Convert(count, typeof(string), null!, Culture));
    }

    [Fact]
    public void 选中数量为正返回文本()
    {
        var text = new SelectedItemsCount2TextConverter().Convert(3, typeof(string), null!, Culture);
        Assert.False(string.IsNullOrEmpty((string?)text));
        Assert.DoesNotContain("{0}", (string)text!);
    }

    [Fact]
    public void 数量文本_单复数分支()
    {
        var converter = new ItemsCount2TextConverter();
        var one = converter.Convert(1, typeof(string), null!, Culture);
        var many = converter.Convert(2, typeof(string), null!, Culture);
        Assert.NotNull(one);
        Assert.NotNull(many);
        Assert.NotEqual((string)one!, (string)many!);
    }

    [Fact]
    public void 数量文本_非整数返回null()
    {
        Assert.Null(new ItemsCount2TextConverter().Convert("3", typeof(string), null!, Culture));
    }

    [Fact]
    public void 详情第一段_文件系统项显示修改日期()
    {
        WpfTestHost.EnsureInitialized();
        var item = new TestFileSystemItem(@"C:\a.txt", "a.txt", dateModified: new DateTime(2024, 1, 2, 3, 4, 5));
        var text = (string)new FileListViewItemDetails0Converter().Convert(item, typeof(string), null!, Culture);
        Assert.Contains("2024", text);
        Assert.Contains(":", text);
    }

    [Fact]
    public void 详情第一段_其它类型返回空串()
    {
        WpfTestHost.EnsureInitialized();
        var item = new TestPlainListItem(@"C:\v", "v");
        Assert.Equal(string.Empty, new FileListViewItemDetails0Converter().Convert(item, typeof(string), null!, Culture));
    }

    [Fact]
    public void 详情第二段_哨兵大小不显示()
    {
        WpfTestHost.EnsureInitialized();
        var item = new TestFileSystemItem(@"C:\a.txt", "a.txt") { FileSize = -1 };
        Assert.Equal(string.Empty, new FileListViewItemDetails1Converter().Convert(item, typeof(string), null!, Culture));
    }

    [Fact]
    public void 详情第二段_普通文件显示大小()
    {
        WpfTestHost.EnsureInitialized();
        var item = new TestFileSystemItem(@"C:\a.txt", "a.txt") { FileSize = 2048 };
        var text = (string)new FileListViewItemDetails1Converter().Convert(item, typeof(string), null!, Culture);
        Assert.Contains("2.00 KB", text);
    }

    [Fact]
    public void 详情第二段_非列表项返回空串()
    {
        Assert.Equal(string.Empty, new FileListViewItemDetails1Converter().Convert("x", typeof(string), null!, Culture));
    }

    [Fact]
    public void 详情转换器ConvertBack不支持()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new SelectedItemsCount2TextConverter().ConvertBack("x", typeof(int), null!, Culture));
        Assert.Throws<InvalidOperationException>(() =>
            new FileListViewItemDetails0Converter().ConvertBack("x", typeof(object), null!, Culture));
        Assert.Throws<InvalidOperationException>(() =>
            new FileListViewItemDetails1Converter().ConvertBack("x", typeof(object), null!, Culture));
    }
}
