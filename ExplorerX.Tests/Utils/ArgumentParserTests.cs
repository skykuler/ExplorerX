using System;
using System.IO;
using ExplorerX.Utils;
using Xunit;

namespace ExplorerX.Tests.Utils;

/// <summary>
/// v1.4.7（F-013）ArgumentParser（Arguments）单元测试：
/// 各开关（长短格式）、未知参数抛 ArgumentException、以 '-' 开头的真实路径优先按路径处理。
/// 纯字符串 + File.Exists/Directory.Exists 判定，不依赖 WPF 线程。
/// </summary>
public class ArgumentParserTests
{
    [Fact]
    public void 长格式开关全部识别()
    {
        var args = new Arguments(new[] { "--help", "--runInBackground", "--requireDebugger", "--multiInstance" });
        Assert.True(args.ShowHelp);
        Assert.True(args.RunInBackground);
        Assert.True(args.RequireDebugger);
        Assert.True(args.MultiInstance);
        Assert.Empty(args.Paths);
    }

    [Fact]
    public void 短格式开关全部识别()
    {
        var args = new Arguments(new[] { "-h", "-b", "-d", "-m" });
        Assert.True(args.ShowHelp);
        Assert.True(args.RunInBackground);
        Assert.True(args.RequireDebugger);
        Assert.True(args.MultiInstance);
        Assert.Empty(args.Paths);
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--help2")]
    [InlineData("--openInNewWindow")]   // v1.2.9 已删除的死选项：必须走 default 明确报错
    [InlineData("-x")]
    [InlineData("-o")]
    public void 未知选项抛出ArgumentException(string arg)
    {
        var ex = Assert.Throws<ArgumentException>(() => new Arguments(new[] { arg }));
        Assert.Equal(arg, ex.Message);
    }

    [Fact]
    public void 普通参数按路径处理_且保持原有顺序()
    {
        var args = new Arguments(new[] { @"C:\Windows", "a.txt", "-b", @"D:\Data" });
        Assert.True(args.RunInBackground);
        Assert.Equal(new[] { @"C:\Windows", "a.txt", @"D:\Data" }, args.Paths);
    }

    [Fact]
    public void 单字符短横线按路径处理()
    {
        // 长度 ≤ 1 的参数一律进 Paths（不当作选项）
        var args = new Arguments(new[] { "-" });
        Assert.Equal(new[] { "-" }, args.Paths);
        Assert.False(args.ShowHelp);
        Assert.False(args.RunInBackground);
    }

    [Fact]
    public void 以短横线开头的真实路径优先按路径处理()
    {
        // 在临时目录下创建名为 "-m" 的目录，切到该目录后传相对路径 "-m"：
        // 必须按路径处理（Paths 命中）而不是解析成 --multiInstance 开关
        var root = Path.Combine(Path.GetTempPath(), "ExplorerXArgTest_" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "-m");
        var originalCurrentDirectory = Environment.CurrentDirectory;
        try
        {
            Directory.CreateDirectory(dir);
            Environment.CurrentDirectory = root;
            var args = new Arguments(new[] { "-m" });
            Assert.Equal(new[] { "-m" }, args.Paths);
            Assert.False(args.MultiInstance);
        }
        finally
        {
            Environment.CurrentDirectory = originalCurrentDirectory;
            try
            {
                Directory.Delete(root, true);
            }
            catch
            {
                // 清理失败不影响断言结果
            }
        }
    }

    [Fact]
    public void 以短横线开头但不存在同名文件时仍按选项解析()
    {
        // 当前目录下不存在名为 "-x" 的路径 → 走选项分支 → 未知选项抛异常
        var originalCurrentDirectory = Environment.CurrentDirectory;
        var root = Path.Combine(Path.GetTempPath(), "ExplorerXArgTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            Environment.CurrentDirectory = root;
            Assert.Throws<ArgumentException>(() => new Arguments(new[] { "-m", "-x" }));
        }
        finally
        {
            Environment.CurrentDirectory = originalCurrentDirectory;
            try
            {
                Directory.Delete(root, true);
            }
            catch
            {
                // 清理失败不影响断言结果
            }
        }
    }
}
