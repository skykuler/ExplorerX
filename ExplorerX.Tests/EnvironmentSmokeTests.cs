using System;
using ExplorerX.Models;
using ExplorerX.Tests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace ExplorerX.Tests;

/// <summary>
/// 环境自检：验证 WPF 测试宿主可用、测试替身可实例化、Win32 自然排序可在测试进程工作。
/// 本文件不覆盖业务逻辑，仅保证后续用例的失败都是业务问题而非环境问题。
/// </summary>
public class EnvironmentSmokeTests
{
    private readonly ITestOutputHelper _output;

    public EnvironmentSmokeTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void WpfHost_初始化成功()
    {
        WpfTestHost.EnsureInitialized();
        Assert.True(WpfTestHost.IsReady);
    }

    [Fact]
    public void 测试替身_可构造且字段可读写()
    {
        WpfTestHost.EnsureInitialized();
        var item = new TestFileSystemItem(@"C:\a\b.txt", "b.txt", dateModified: new DateTime(2024, 1, 2, 3, 4, 5));
        Assert.Equal("b.txt", item.Name);
        Assert.Equal(@"C:\a\b.txt", item.FullPath);
        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 5), item.DateModified);
        Assert.Equal(DateTime.MaxValue, item.DateCreated);
    }

    [Fact]
    public void SortByComparer_可实例化()
    {
        WpfTestHost.EnsureInitialized();
        var comparer = new FileView.SortByComparer(DetailListType.Name, true);
        var a = new TestFileSystemItem(@"C:\a.txt", "a.txt");
        var b = new TestFileSystemItem(@"C:\b.txt", "b.txt");
        _output.WriteLine("compare=" + comparer.Compare(a, b));
        Assert.True(comparer.Compare(a, b) < 0);
    }
}
