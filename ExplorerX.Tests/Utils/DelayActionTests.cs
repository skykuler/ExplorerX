using System;
using System.Threading;
using ExplorerX.Utils;
using Xunit;

namespace ExplorerX.Tests.Utils;

/// <summary>
/// v1.4.7（F-013）DelayAction 单元测试：
/// 多次 Start 合并为延迟后一次触发、Stop 取消、触发后可再次 Start。
/// </summary>
public class DelayActionTests
{
    [Fact]
    public void 多次Start_延迟窗口内合并_只触发一次()
    {
        var count = 0;
        using var fired = new ManualResetEventSlim(false);
        var action = new DelayAction(TimeSpan.FromMilliseconds(80), () =>
        {
            Interlocked.Increment(ref count);
            fired.Set();
        });

        action.Start();
        Thread.Sleep(25);
        action.Start();   // 推迟触发时间：两次请求只应触发一次

        Assert.True(fired.Wait(3000), "延迟回调未在预期时间内触发");
        Thread.Sleep(150);   // 再等待一段时间，确认没有第二次触发
        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public void Stop后不再触发()
    {
        var count = 0;
        var action = new DelayAction(TimeSpan.FromMilliseconds(40), () => Interlocked.Increment(ref count));
        action.Start();
        action.Stop();
        Thread.Sleep(250);
        Assert.Equal(0, Volatile.Read(ref count));
    }

    [Fact]
    public void Stop后再次Start_可以重新触发()
    {
        var count = 0;
        using var fired = new ManualResetEventSlim(false);
        var action = new DelayAction(TimeSpan.FromMilliseconds(40), () =>
        {
            Interlocked.Increment(ref count);
            fired.Set();
        });

        action.Start();
        action.Stop();
        Thread.Sleep(100);
        Assert.Equal(0, Volatile.Read(ref count));

        action.Start();
        Assert.True(fired.Wait(3000), "Stop 后重新 Start 未触发");
        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public void 触发完成后再次Start_会再触发一次()
    {
        var count = 0;
        using var first = new ManualResetEventSlim(false);
        using var second = new ManualResetEventSlim(false);
        var action = new DelayAction(TimeSpan.FromMilliseconds(30), () =>
        {
            var now = Interlocked.Increment(ref count);
            if (now == 1)
            {
                first.Set();
            }
            else if (now == 2)
            {
                second.Set();
            }
        });

        action.Start();
        Assert.True(first.Wait(3000), "第一次触发超时");
        action.Start();
        Assert.True(second.Wait(3000), "第二次触发超时");
        Assert.Equal(2, Volatile.Read(ref count));
    }

    [Fact]
    public void 回调异常被隔离_不向外传播()
    {
        // 回调抛异常不应成为未观察任务异常（DelayAction 内部隔离并只看 Debug.WriteLine）
        using var fired = new ManualResetEventSlim(false);
        var action = new DelayAction(TimeSpan.FromMilliseconds(20), () =>
        {
            fired.Set();
            throw new InvalidOperationException("expected in test");
        });

        action.Start();
        Assert.True(fired.Wait(3000));
        Thread.Sleep(50);   // 等待回调内的异常被 DelayAction 捕获，无未处理异常逃逸
    }
}
