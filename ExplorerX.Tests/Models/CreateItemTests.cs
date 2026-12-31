using System;
using System.IO;
using ExplorerX.Models;
using ExplorerX.Tests.Infrastructure;
using Xunit;

namespace ExplorerX.Tests.Models;

/// <summary>
/// v1.4.3：新建流程（CreateCommand → OnCreate → 自动进入内联重命名）的默认名生成与创建语义回归。
/// "新建后自动进入内联重命名"依赖这条链路产出可靠的默认名：
/// 默认名与现有项冲突时自动顺延编号（Windows 行为："新建文件夹 (2)"）、
/// 目标已存在时 Create 返回 false（走"无法创建"错误提示，不覆盖已有项）。
/// </summary>
public class CreateItemTests : IDisposable
{
    /// <summary>CreateFileItem 构造函数为 protected（公开入口是注册表枚举的 Items 集合），
    /// 测试用最小子类构造 .txt 项，语义与真实"新建文本文档"菜单项一致</summary>
    private sealed class TestTxtItem : CreateFileItem
    {
        public TestTxtItem() : base(".txt") { }
    }

    private readonly string _dir;

    public CreateItemTests()
    {
        // v1.4.3（QA-2 修复）：必须先初始化 WPF 测试宿主——CreateFolderItem.Singleton
        // 的静态构造会读取 IconHelper.EmptyFolderDrawingImage → Application.Current.Resources，
        // Application 未就绪时抛 NRE 且**静态构造失败进程级毒化**（后续大量无关用例连带失败）。
        // 原实现漏调本方法，隔离运行 2/3 例确定性失败、全套件两次实测 73 失败/303 通过
        WpfTestHost.EnsureInitialized();

        _dir = Path.Combine(Path.GetTempPath(), "ExplorerX_CreateItemTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* 清理失败不影响断言 */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 新建文件夹_默认名创建成功且冲突时自动顺延()
    {
        var folderItem = CreateFolderItem.Singleton;

        var firstName = folderItem.GetCreateName(_dir);
        Assert.False(string.IsNullOrWhiteSpace(firstName));
        Assert.True(folderItem.Create(_dir, firstName));
        Assert.True(Directory.Exists(Path.Combine(_dir, firstName)));

        // 同名已存在 → 默认名顺延，不与首个冲突（Windows 行为）
        var secondName = folderItem.GetCreateName(_dir);
        Assert.NotEqual(firstName, secondName);
        Assert.True(folderItem.Create(_dir, secondName));
        Assert.True(Directory.Exists(Path.Combine(_dir, secondName)));
    }

    [Fact]
    public void 新建文件夹_目标已存在时Create返回False()
    {
        var folderItem = CreateFolderItem.Singleton;
        var name = folderItem.GetCreateName(_dir);
        Assert.True(folderItem.Create(_dir, name));

        // 已存在 → 返回 false，OnCreate 提示"无法创建"而不覆盖
        Assert.False(folderItem.Create(_dir, name));
    }

    [Fact]
    public void 新建文本文档_默认名创建成功且冲突时自动顺延()
    {
        var txtItem = new TestTxtItem();

        var firstName = txtItem.GetCreateName(_dir);
        Assert.EndsWith(".txt", firstName);
        Assert.True(txtItem.Create(_dir, firstName));
        Assert.True(File.Exists(Path.Combine(_dir, firstName)));

        var secondName = txtItem.GetCreateName(_dir);
        Assert.NotEqual(firstName, secondName);
        Assert.True(txtItem.Create(_dir, secondName));
        Assert.True(File.Exists(Path.Combine(_dir, secondName)));
    }
}
