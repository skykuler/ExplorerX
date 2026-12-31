using System.Threading;
using System.Threading.Tasks;
using ExplorerX.Utils.Collections;
using Xunit;

namespace ExplorerX.Tests.Utils;

/// <summary>
/// v1.4.7（F-013）LimitedDictionary 单元测试：
/// 容量淘汰（最早添加）、覆盖已有键不重复入队、GetOrAdd 单次构建与并发安全。
/// </summary>
public class LimitedDictionaryTests
{
    [Fact]
    public void 超出容量_淘汰最早添加的项()
    {
        var dict = new LimitedDictionary<int, string>(2);
        dict.Add(1, "a");
        dict.Add(2, "b");
        dict.Add(3, "c");   // 容量满 → 淘汰最早入队的 1

        Assert.False(dict.TryGetValue(1, out _));
        Assert.True(dict.TryGetValue(2, out var v2));
        Assert.Equal("b", v2);
        Assert.True(dict.TryGetValue(3, out var v3));
        Assert.Equal("c", v3);
    }

    [Fact]
    public void 覆盖已有键_更新值且不重复入队_不触发额外淘汰()
    {
        var dict = new LimitedDictionary<int, string>(2);
        dict.Add(1, "a");
        dict.Add(2, "b");
        dict.Add(1, "A");   // 覆盖：不入队、不淘汰
        Assert.True(dict.TryGetValue(1, out var v1));
        Assert.Equal("A", v1);

        dict.Add(3, "c");   // 此时最早入队的仍是 1 → 淘汰 1
        Assert.False(dict.TryGetValue(1, out _));
        Assert.True(dict.TryGetValue(2, out _));
        Assert.True(dict.TryGetValue(3, out _));
    }

    [Fact]
    public void GetOrAdd_已存在时直接返回_不调用工厂()
    {
        var dict = new LimitedDictionary<int, string>(4);
        dict.Add(1, "existing");
        var factoryCalls = 0;
        var value = dict.GetOrAdd(1, _ =>
        {
            factoryCalls++;
            return "built";
        });
        Assert.Equal("existing", value);
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public void GetOrAdd_不存在时构建一次并纳入容量淘汰()
    {
        var dict = new LimitedDictionary<int, string>(2);
        var first = dict.GetOrAdd(1, _ => "built-1");
        Assert.Equal("built-1", first);
        Assert.True(dict.TryGetValue(1, out var cached));
        Assert.Equal("built-1", cached);

        dict.Add(2, "b");
        dict.Add(3, "c");   // 淘汰 1（最早入队）
        Assert.False(dict.TryGetValue(1, out _));
    }

    [Fact]
    public async Task 并发GetOrAdd_同一键只构建一次()
    {
        var dict = new LimitedDictionary<int, int>(4);
        var factoryCalls = 0;

        var tasks = new Task<int>[16];
        for (var i = 0; i < tasks.Length; i++)
        {
            tasks[i] = Task.Run(() => dict.GetOrAdd(7, key =>
            {
                Interlocked.Increment(ref factoryCalls);
                Thread.Sleep(5);   // 放大并发窗口：其余线程应在锁外等待，而不是各自构建
                return key * 10;
            }));
        }

        var results = await Task.WhenAll(tasks);
        Assert.Equal(1, Volatile.Read(ref factoryCalls));
        foreach (var result in results)
        {
            Assert.Equal(70, result);
        }
    }
}
