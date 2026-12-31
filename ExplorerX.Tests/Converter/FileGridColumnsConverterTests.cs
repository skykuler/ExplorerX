using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using ExplorerX.Converter;
using ExplorerX.Models;
using Xunit;

namespace ExplorerX.Tests.Converter;

/// <summary>
/// <see cref="FileGridDataGridColumnsConverter"/>：按 FileView 的列定义生成 GridView 列。
/// 只使用 DataTemplate 引用（本测试不加载 XAML 模板），因此不需要 STA。
/// </summary>
public class FileGridDataGridColumnsConverterTests
{
    private static FileGridDataGridColumnsConverter CreateConverter() => new()
    {
        Name = new DataTemplate(),
        DateModified = new DataTemplate(),
        Type = new DataTemplate(),
        FileSize = new DataTemplate(),
        CreationDate = new DataTemplate(),
        AvailableSpace = new DataTemplate(),
        TotalSpace = new DataTemplate(),
        FillRatio = new DataTemplate(),
        FileSystem = new DataTemplate(),
        FullPath = new DataTemplate()
    };

    [Fact]
    public void 本地文件夹默认四列()
    {
        var columns = new GridViewColumnCollection();
        CreateConverter().Convert(columns, new FileView { PathType = PathType.LocalFolder });

        Assert.Equal(4, columns.Count);
        Assert.Equal(new[] { 300d, 200d, 100d, 100d }, new[] { columns[0].Width, columns[1].Width, columns[2].Width, columns[3].Width });
    }

    [Fact]
    public void 主页默认六列()
    {
        var columns = new GridViewColumnCollection();
        CreateConverter().Convert(columns, new FileView { PathType = PathType.Home });
        Assert.Equal(6, columns.Count);
    }

    [Fact]
    public void 搜索默认五列()
    {
        var columns = new GridViewColumnCollection();
        CreateConverter().Convert(columns, new FileView { PathType = PathType.Search });
        Assert.Equal(5, columns.Count);
    }

    [Fact]
    public void 自定义列覆盖默认值()
    {
        var view = new FileView
        {
            PathType = PathType.LocalFolder,
            DetailLists = new List<DetailList>
            {
                new(DetailListType.Name, 111),
                new(DetailListType.FileSize, 222)
            }
        };
        var columns = new GridViewColumnCollection();
        CreateConverter().Convert(columns, view);

        Assert.Equal(2, columns.Count);
        Assert.Equal(111, columns[0].Width);
        Assert.Equal(222, columns[1].Width);
    }

    [Fact]
    public void 名称列宽度可被外部覆盖()
    {
        var view = new FileView
        {
            PathType = PathType.LocalFolder,
            DetailLists = new List<DetailList> { new(DetailListType.Name, 111) }
        };
        var columns = new GridViewColumnCollection();
        CreateConverter().Convert(columns, view, nameColumnWidth: 999);
        Assert.Equal(999, columns[0].Width);
    }

    [Fact]
    public void 重复调用先清空旧列()
    {
        var converter = CreateConverter();
        var columns = new GridViewColumnCollection();
        converter.Convert(columns, new FileView { PathType = PathType.Home });
        converter.Convert(columns, new FileView { PathType = PathType.LocalFolder });
        Assert.Equal(4, columns.Count);
    }

    [Fact]
    public void 创建日期缺少模板时跳过该列()
    {
        var view = new FileView
        {
            PathType = PathType.LocalFolder,
            DetailLists = new List<DetailList>
            {
                new(DetailListType.Name, 100),
                new(DetailListType.DateCreated, 200)
            }
        };
        var converter = CreateConverter();
        converter.CreationDate = null;

        var columns = new GridViewColumnCollection();
        converter.Convert(columns, view);

        // 无模板：只保留名称列（原实现会添加有表头无内容的空白列）
        Assert.Single(columns);
    }

    [Fact]
    public void 未知列类型被忽略()
    {
        var view = new FileView
        {
            PathType = PathType.LocalFolder,
            DetailLists = new List<DetailList> { new((DetailListType)200, 100) }
        };
        var columns = new GridViewColumnCollection();
        CreateConverter().Convert(columns, view);
        Assert.Empty(columns);
    }
}
