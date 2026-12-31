using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using ExplorerX.Models;
using ExplorerX.Models.Enums;
using ExplorerX.Tests.Infrastructure;
using Xunit;

namespace ExplorerX.Tests.Models;

public class SortByComparerTests
{
    private static FileView.SortByComparer Comparer(DetailListType sortBy, bool ascending = true)
    {
        WpfTestHost.EnsureInitialized();
        return new FileView.SortByComparer(sortBy, ascending);
    }

    private static TestFileSystemItem File(string name, long size = 0, string? type = null,
        DateTime? modified = null, DateTime? created = null)
    {
        return new TestFileSystemItem(@"C:\dir\" + name, name, false, modified, created)
        {
            FileSize = size,
            Type = type
        };
    }

    private static TestFileSystemItem Folder(string name, DateTime? modified = null, DateTime? created = null)
    {
        return new TestFileSystemItem(@"C:\dir\" + name, name, true, modified, created);
    }

    // ── 名称（自然排序） ────────────────────────────────────────────

    [Fact]
    public void 名称升序_字典序()
    {
        var c = Comparer(DetailListType.Name);
        Assert.True(c.Compare(File("a.txt"), File("b.txt")) < 0);
        Assert.True(c.Compare(File("b.txt"), File("a.txt")) > 0);
    }

    [Fact]
    public void 名称降序_方向取反()
    {
        var c = Comparer(DetailListType.Name, false);
        Assert.True(c.Compare(File("a.txt"), File("b.txt")) > 0);
        Assert.True(c.Compare(File("b.txt"), File("a.txt")) < 0);
    }

    [Fact]
    public void 名称自然排序_数字段按数值比较()
    {
        // Windows 资源管理器同款 StrCmpLogicalW："2" < "10"
        var c = Comparer(DetailListType.Name);
        Assert.True(c.Compare(File("2.txt"), File("10.txt")) < 0);
        Assert.True(c.Compare(File("file2.txt"), File("file10.txt")) < 0);
    }

    [Fact]
    public void 名称排序_忽略大小写()
    {
        var c = Comparer(DetailListType.Name);
        Assert.Equal(0, c.Compare(File("abc"), File("ABC")));
    }

    [Fact]
    public void 名称排序_中文可比较()
    {
        var c = Comparer(DetailListType.Name);
        var result = c.Compare(File("中文1.txt"), File("中文2.txt"));
        Assert.True(result < 0);
    }

    [Fact]
    public void 名称排序_相同为0()
    {
        var c = Comparer(DetailListType.Name);
        Assert.Equal(0, c.Compare(File("same.txt"), File("same.txt")));
    }

    // ── 文件大小 ───────────────────────────────────────────────────

    [Fact]
    public void 大小升序()
    {
        var c = Comparer(DetailListType.FileSize);
        Assert.True(c.Compare(File("a", 100), File("b", 200)) < 0);
        Assert.True(c.Compare(File("a", 200), File("b", 100)) > 0);
        Assert.Equal(0, c.Compare(File("a", 100), File("b", 100)));
    }

    [Fact]
    public void 大小降序()
    {
        var c = Comparer(DetailListType.FileSize, false);
        Assert.True(c.Compare(File("a", 100), File("b", 200)) > 0);
    }

    [Fact]
    public void 大小排序_负数哨兵值排最前()
    {
        // 文件夹/未就绪驱动器用 -1 表示"无大小"，升序时应排在 0 字节之前
        var c = Comparer(DetailListType.FileSize);
        Assert.True(c.Compare(File("folder", -1), File("empty", 0)) < 0);
    }

    // ── 类型 ───────────────────────────────────────────────────────

    [Fact]
    public void 类型排序_序数比较()
    {
        var c = Comparer(DetailListType.Type);
        Assert.True(c.Compare(File("a", type: "abc"), File("b", type: "abd")) < 0);
        Assert.True(c.Compare(File("a", type: "abd"), File("b", type: "abc")) > 0);
    }

    [Fact]
    public void 类型排序_null排最前()
    {
        var c = Comparer(DetailListType.Type);
        Assert.True(c.Compare(File("a", type: null), File("b", type: "abc")) < 0);
        Assert.Equal(0, c.Compare(File("a", type: null), File("b", type: null)));
    }

    [Fact]
    public void 类型排序_中文类型描述()
    {
        var c = Comparer(DetailListType.Type);
        var result = c.Compare(File("a", type: "文本文件"), File("b", type: "文件夹"));
        Assert.NotEqual(0, result);
        Assert.Equal(-result, c.Compare(File("b", type: "文件夹"), File("a", type: "文本文件")));
    }

    // ── 修改日期 ───────────────────────────────────────────────────

    [Fact]
    public void 修改日期升序()
    {
        var c = Comparer(DetailListType.DateModified);
        Assert.True(c.Compare(File("a", modified: new DateTime(2020, 1, 1)),
                              File("b", modified: new DateTime(2021, 1, 1))) < 0);
    }

    [Fact]
    public void 修改日期降序()
    {
        var c = Comparer(DetailListType.DateModified, false);
        Assert.True(c.Compare(File("a", modified: new DateTime(2020, 1, 1)),
                              File("b", modified: new DateTime(2021, 1, 1))) > 0);
    }

    [Fact]
    public void 修改日期相同_按名称次级排序()
    {
        var t = new DateTime(2022, 5, 5);
        var c = Comparer(DetailListType.DateModified);
        Assert.True(c.Compare(File("a.txt", modified: t), File("b.txt", modified: t)) < 0);
        Assert.True(c.Compare(File("b.txt", modified: t), File("a.txt", modified: t)) > 0);
        Assert.Equal(0, c.Compare(File("a.txt", modified: t), File("a.txt", modified: t)));
    }

    [Fact]
    public void 修改日期_非文件系统项排最后()
    {
        var c = Comparer(DetailListType.DateModified);
        var plain = new TestPlainListItem(@"C:\virtual", "virtual");
        var file = File("a", modified: DateTime.MaxValue.AddDays(-1));
        Assert.True(c.Compare(file, plain) < 0);
        Assert.True(c.Compare(plain, file) > 0);
        // 两个非文件系统项：日期相同 -> 退化为名称比较
        Assert.True(c.Compare(new TestPlainListItem("C:\\v1", "aa"), new TestPlainListItem("C:\\v2", "bb")) < 0);
    }

    // ── 创建日期 ───────────────────────────────────────────────────

    [Fact]
    public void 创建日期升序()
    {
        var c = Comparer(DetailListType.DateCreated);
        Assert.True(c.Compare(File("a", created: new DateTime(2020, 1, 1)),
                              File("b", created: new DateTime(2021, 1, 1))) < 0);
    }

    [Fact]
    public void 创建日期相同_按名称次级排序()
    {
        var t = new DateTime(2022, 5, 5);
        var c = Comparer(DetailListType.DateCreated);
        Assert.True(c.Compare(File("a", created: t), File("b", created: t)) < 0);
    }

    [Fact]
    public void 创建日期_非文件系统项排最后()
    {
        var c = Comparer(DetailListType.DateCreated);
        var plain = new TestPlainListItem(@"C:\virtual", "virtual");
        Assert.True(c.Compare(File("a", created: new DateTime(2000, 1, 1)), plain) < 0);
    }

    // ── 文件夹优先 ─────────────────────────────────────────────────

    [Fact]
    public void 文件夹始终排在文件前_升序()
    {
        var c = Comparer(DetailListType.Name);
        Assert.True(c.Compare(Folder("zzz"), File("aaa")) < 0);
        Assert.True(c.Compare(File("aaa"), Folder("zzz")) > 0);
    }

    [Fact]
    public void 降序时文件夹排到最末_与资源管理器不一致_已知缺陷()
    {
        // 实现：i1.IsFolder ? -sign : sign。sign=-1 时文件夹返回 +1，降序排序后文件夹落到最末；
        // Windows 资源管理器在升降序下都保持文件夹在前。此处锁定当前行为（见报告"可疑逻辑"）。
        var c = Comparer(DetailListType.Name, false);
        Assert.True(c.Compare(Folder("aaa"), File("zzz")) > 0);
        Assert.True(c.Compare(File("zzz"), Folder("aaa")) < 0);
    }

    [Fact]
    public void 同为文件夹按名称比较()
    {
        var c = Comparer(DetailListType.Name);
        Assert.True(c.Compare(Folder("a"), Folder("b")) < 0);
    }

    // ── null / 异构对象 ────────────────────────────────────────────

    [Fact]
    public void null与列表项_列表项更大()
    {
        var c = Comparer(DetailListType.Name);
        Assert.Equal(-1, c.Compare(null, File("a")));
        Assert.Equal(1, c.Compare(File("a"), null));
        Assert.Equal(0, c.Compare(null, null));
    }

    [Fact]
    public void 非列表项视为相等_不抛异常()
    {
        var c = Comparer(DetailListType.Name);
        Assert.Equal(0, c.Compare("abc", "def"));
        Assert.Equal(0, c.Compare(42, File("a")));
        Assert.Equal(0, c.Compare(new object(), new object()));
    }

    // ── 未知排序字段回退 ───────────────────────────────────────────

    [Fact]
    public void 未知排序字段回退为名称排序()
    {
        var c = Comparer(DetailListType.FullPath);
        Assert.True(c.Compare(File("a.txt"), File("b.txt")) < 0);
    }

    [Fact]
    public void 排序字段与升降序组合_可对列表稳定排序()
    {
        var c = Comparer(DetailListType.FileSize, false);
        var items = new List<FileListViewItem>
        {
            File("a", 10), File("b", 30), Folder("folder"), File("c", 20)
        };
        items.Sort((x, y) => c.Compare(x, y));
        // 降序 + 文件夹规则：文件按大小降序在前，文件夹（无大小=0）被排到最后
        Assert.Equal(new[] { "b", "c", "a", "folder" }, items.Select(i => i.Name));
    }
}

public class FileViewModelTests
{
    [Fact]
    public void 全局默认路径为星号()
    {
        Assert.Equal("*", FileView.GlobalDefaultPath);
        // 星号不是合法路径字符，不会与真实目录冲突
        Assert.DoesNotContain('*', new[] { '\\', '/', ':', '"', '<', '>', '|', '?' });
    }

    [Theory]
    [InlineData(DetailListType.Name, ViewSortGroup.SortByName)]
    [InlineData(DetailListType.DateModified, ViewSortGroup.SortByDateModified)]
    [InlineData(DetailListType.Type, ViewSortGroup.SortByType)]
    [InlineData(DetailListType.FileSize, ViewSortGroup.SortByFileSize)]
    [InlineData(DetailListType.DateCreated, ViewSortGroup.SortByDateCreated)]
    [InlineData(DetailListType.FullPath, (ViewSortGroup)0)]
    [InlineData(DetailListType.AvailableSpace, (ViewSortGroup)0)]
    public void SortByIndex映射(DetailListType sortBy, ViewSortGroup expected)
    {
        var view = new FileView { SortBy = sortBy };
        Assert.Equal(expected, view.SortByIndex);
    }

    [Theory]
    [InlineData(DetailListType.Name, ViewSortGroup.GroupByName)]
    [InlineData(DetailListType.DateModified, ViewSortGroup.GroupByDateModified)]
    [InlineData(DetailListType.Type, ViewSortGroup.GroupByType)]
    [InlineData(DetailListType.FileSize, ViewSortGroup.GroupByFileSize)]
    [InlineData(null, ViewSortGroup.GroupByNone)]
    public void GroupByIndex映射(DetailListType? groupBy, ViewSortGroup expected)
    {
        var view = new FileView { GroupBy = groupBy };
        Assert.Equal(expected, view.GroupByIndex);
    }

    [Fact]
    public void FileViewTypeIndex_图标尺寸分档()
    {
        var view = new FileView { FileViewType = FileViewType.Icons, ItemWidth = 200, ItemHeight = 250 };
        Assert.Equal(ViewSortGroup.LargeIcons, view.FileViewTypeIndex);

        view.ItemWidth = 120;
        view.ItemHeight = 150;
        Assert.Equal(ViewSortGroup.MediumIcons, view.FileViewTypeIndex);

        view.ItemWidth = 80;
        view.ItemHeight = 90;
        Assert.Equal(ViewSortGroup.SmallIcons, view.FileViewTypeIndex);
    }

    [Theory]
    [InlineData(FileViewType.List, ViewSortGroup.List)]
    [InlineData(FileViewType.Details, ViewSortGroup.Details)]
    [InlineData(FileViewType.Tiles, ViewSortGroup.Tiles)]
    [InlineData(FileViewType.Content, ViewSortGroup.Content)]
    public void FileViewTypeIndex_非图标视图(FileViewType type, ViewSortGroup expected)
    {
        var view = new FileView { FileViewType = type };
        Assert.Equal(expected, view.FileViewTypeIndex);
    }

    [Fact]
    public void ItemSize_非正宽度返回NaN()
    {
        var view = new FileView();
        Assert.True(double.IsNaN(view.ItemSize.Width));
        Assert.True(double.IsNaN(view.ItemSize.Height));

        view.ItemWidth = 100;
        view.ItemHeight = 50;
        Assert.Equal(100, view.ItemSize.Width);
        Assert.Equal(50, view.ItemSize.Height);
    }

    [Fact]
    public void ItemSize_写入NaN转为0()
    {
        var view = new FileView();
        view.ItemSize = new System.Windows.Size(double.NaN, double.NaN);
        Assert.Equal(0, view.ItemWidth);
        Assert.Equal(0, view.ItemHeight);
    }

    [Fact]
    public void DetailLists_编解码往返()
    {
        var view = new FileView
        {
            DetailLists = new List<DetailList>
            {
                new(DetailListType.Name, 300),
                new(DetailListType.DateModified, 200.5),
                new(DetailListType.FileSize, -1)
            }
        };

        var decoded = view.DetailLists!;
        Assert.Equal(3, decoded.Count);
        Assert.Equal(DetailListType.Name, decoded[0].ListType);
        Assert.Equal(300, decoded[0].Width);
        Assert.Equal(DetailListType.DateModified, decoded[1].ListType);
        Assert.Equal(200.5, decoded[1].Width);
        Assert.Equal(-1, decoded[2].Width);
    }

    [Fact]
    public void DetailLists_空集合编码为null()
    {
        var view = new FileView { DetailLists = new List<DetailList>() };
        Assert.Null(view.DetailListsData);
        Assert.Null(view.DetailLists);

        view.DetailLists = null;
        Assert.Null(view.DetailListsData);
    }

    [Fact]
    public void DetailLists_损坏数据返回null()
    {
        // 旧版本只写 2 字节 double 残留：长度不是 9 的倍数 -> 放弃解码
        var view = new FileView { DetailListsData = new byte[] { 1, 2, 3 } };
        Assert.Null(view.DetailLists);
    }

    [Fact]
    public void DetailLists_缓存随数据引用失效()
    {
        var view = new FileView { DetailLists = new List<DetailList> { new(DetailListType.Name, 100) } };
        var first = view.DetailLists;
        Assert.Same(first, view.DetailLists);

        view.DetailLists = new List<DetailList> { new(DetailListType.Type, 50) };
        var second = view.DetailLists;
        Assert.NotSame(first, second);
        Assert.Equal(DetailListType.Type, second![0].ListType);
    }

    [Fact]
    public void DetailList_编码长度不足抛ArgumentException()
    {
        var list = new DetailList(DetailListType.Name, 10);
        var buf = new byte[list.Length - 1];
        Assert.Throws<ArgumentException>(() => list.Encode(buf));
    }

    [Fact]
    public void DetailList_解码长度不足抛ArgumentException()
    {
        var list = new DetailList();
        Assert.Throws<ArgumentException>(() => list.Decode(new byte[list.Length - 1]));
    }

    [Fact]
    public void DetailList_默认列按路径类型区分()
    {
        Assert.Equal(6, DetailList.GetDefaultLists(PathType.Home).Length);
        Assert.Equal(4, DetailList.GetDefaultLists(PathType.LocalFolder).Length);
        Assert.Equal(5, DetailList.GetDefaultLists(PathType.Search).Length);
        // 未列出的类型回退本地文件夹默认
        Assert.Same(DetailList.GetDefaultLists(PathType.LocalFolder), DetailList.GetDefaultLists(PathType.Zip));
    }

    [Fact]
    public void 属性变更_直接通知()
    {
        var view = new FileView();
        var changed = new List<string>();
        view.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        // 注意：主属性本身走 StageChange（仅在 StageChangeEnabled 时记录、由 CommitChange 统一通知），
        // 非暂存实例只会直接收到派生索引属性的通知——这是当前实现的真实行为（见报告"可疑逻辑"）。
        view.SortBy = DetailListType.FileSize;
        Assert.Contains(nameof(FileView.SortByIndex), changed);
        Assert.DoesNotContain(nameof(FileView.SortBy), changed);

        view.IsAscending = true;
        Assert.Contains(nameof(FileView.IsAscending), changed);

        view.FileViewType = FileViewType.Tiles;
        Assert.Contains(nameof(FileView.FileViewTypeIndex), changed);
        Assert.DoesNotContain(nameof(FileView.FileViewType), changed);

        view.GroupBy = DetailListType.Type;
        Assert.Contains(nameof(FileView.GroupBy), changed);
        Assert.Contains(nameof(FileView.GroupByIndex), changed);
    }

    [Fact]
    public void 属性未变化不通知()
    {
        var view = new FileView();
        var count = 0;
        view.PropertyChanged += (_, _) => count++;
        view.SortBy = DetailListType.Name;   // 默认值就是 Name
        view.IsAscending = false;            // 默认值就是 false
        Assert.Equal(0, count);
    }

    [Fact]
    public void 暂存模式_提交后才通知并清空()
    {
        var view = new FileView { StageChangeEnabled = true };
        var changed = new List<string>();
        view.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        view.FullPath = @"C:\a";
        Assert.Empty(changed);          // 暂存中：主属性不通知

        view.SortBy = DetailListType.FileSize;
        // 派生索引属性不走暂存，仍然立即通知（当前实现的真实行为）
        Assert.Equal(new[] { nameof(FileView.SortByIndex) }, changed);

        changed.Clear();
        view.CommitChange();
        Assert.Contains(nameof(FileView.FullPath), changed);
        Assert.Contains(nameof(FileView.SortBy), changed);

        changed.Clear();
        view.CommitChange();            // 已清空：不再重复通知
        Assert.Empty(changed);
    }

    [Fact]
    public void StageAllChanges_暂存全部派生属性()
    {
        var view = new FileView { StageChangeEnabled = true };
        var changed = new List<string>();
        view.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        view.StageAllChanges();
        view.CommitChange();

        Assert.Contains(nameof(FileView.DetailLists), changed);
        Assert.Contains(nameof(FileView.SortByIndex), changed);
        Assert.Contains(nameof(FileView.GroupByIndex), changed);
        Assert.Contains(nameof(FileView.FileViewTypeIndex), changed);
        Assert.Contains(nameof(FileView.ItemSize), changed);
    }

    [Fact]
    public void 未启用暂存时StageAllChanges无效果()
    {
        var view = new FileView();
        view.StageAllChanges();
        var changed = new List<string>();
        view.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
        view.CommitChange();
        Assert.Empty(changed);
    }
}
