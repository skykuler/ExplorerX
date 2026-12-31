using System;
using System.Collections.Generic;
using System.Windows.Threading;
using ExplorerX.Utils.Collections;
using Xunit;

namespace ExplorerX.Tests.Utils;

/// <summary>
/// v1.4.7（F-010 / PF-010）ConcurrentObservableCollection 回归测试：
/// Insert 非法索引不得污染去重集合；带比较器的 O(1) AddIfNotExists / Replace。
/// </summary>
public class ConcurrentObservableCollectionTests
{
    private static ConcurrentObservableCollection<string> Create(IEqualityComparer<string>? comparer = null)
    {
        var collection = new ConcurrentObservableCollection<string>(Dispatcher.CurrentDispatcher, comparer);
        collection.UseHashSet = true;
        return collection;
    }

    [Fact]
    public void Insert非法索引后_去重集合未被污染_Add仍可添加()
    {
        // F-010：原实现先 itemSet.Add 再 items.Insert——非法索引抛异常后 itemSet 残留该项，
        // 之后 Add 被去重静默拦截（Count 恒为 0）
        var c = Create();
        Assert.Throws<ArgumentOutOfRangeException>(() => c.Insert(5, "x"));
        c.Add("x");
        c.Add("x");
        Assert.Equal("x", Assert.Single(c));
    }

    [Fact]
    public void AddIfNotExists_带比较器_按比较器判重返回既有项()
    {
        var c = Create(StringComparer.OrdinalIgnoreCase);
        Assert.Equal("abc", c.AddIfNotExists("abc"));
        Assert.Equal("abc", c.AddIfNotExists("ABC"));   // 命中既有项（忽略大小写），不重复添加
        Assert.Single(c);
    }

    [Fact]
    public void Replace_旧项存在时原位替换并同步去重集合()
    {
        var c = Create(StringComparer.OrdinalIgnoreCase);
        c.AddRange("a", "b", "c");
        Assert.True(c.Replace("b", "B"));
        Assert.Equal(3, c.Count);
        Assert.Equal("B", c[1]);
        Assert.Contains("B", c);
        Assert.DoesNotContain("b", c);
        // 替换后去重集合同步：忽略大小写再查 "b" 命中既有 "B"
        Assert.Equal("B", c.AddIfNotExists("b"));
        Assert.Equal(3, c.Count);
    }

    [Fact]
    public void Replace_旧项不在集合中返回false()
    {
        var c = Create();
        c.Add("a");
        Assert.False(c.Replace("missing", "x"));
        Assert.Equal("a", Assert.Single(c));
    }
}
