using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using ExplorerX.Command;
using ExplorerX.Models;
using ExplorerX.Tests.Infrastructure;
using Xunit;

namespace ExplorerX.Tests.Command;

/// <summary>最小化的 <see cref="IDataObject"/> 替身，只实现被测代码用到的读取面。</summary>
internal sealed class FakeDataObject : IDataObject
{
    private readonly Dictionary<string, object?> _data = new(StringComparer.Ordinal);
    private readonly HashSet<string> _throwingFormats = new(StringComparer.Ordinal);

    public void Set(string format, object? value) => _data[format] = value;

    public void ThrowOn(string format) => _throwingFormats.Add(format);

    public object? GetData(string format) => GetData(format, true);

    public object? GetData(Type format) => null;

    public object? GetData(string format, bool autoConvert)
    {
        if (_throwingFormats.Contains(format))
        {
            throw new InvalidOperationException("模拟外部剪贴板数据损坏");
        }
        return _data.TryGetValue(format, out var value) ? value : null;
    }

    public bool GetDataPresent(string format) => GetDataPresent(format, true);

    public bool GetDataPresent(Type format) => false;

    public bool GetDataPresent(string format, bool autoConvert) => _data.ContainsKey(format);

    public string[] GetFormats() => _data.Keys.ToArray();

    public string[] GetFormats(bool autoConvert) => GetFormats();

    public void SetData(object data) => _data[data.GetType().FullName!] = data;

    public void SetData(string format, object data) => _data[format] = data;

    public void SetData(Type format, object data) => _data[format.FullName!] = data;

    public void SetData(string format, object data, bool autoConvert) => _data[format] = data;
}

public class PreferredDropEffectTests
{
    private const string Format = "Preferred DropEffect";
    private const int Move = 2;
    private const int Copy = 1;

    private static readonly MethodInfo Method = typeof(FileItemCommand).GetMethod(
        "TryReadPreferredDropEffect",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("找不到 FileItemCommand.TryReadPreferredDropEffect");

    private static (bool Returned, bool IsMove) Read(IDataObject data)
    {
        var args = new object?[] { data, null };
        var returned = (bool)Method.Invoke(null, args)!;
        return (returned, (bool)args[1]!);
    }

    private static MemoryStream Dword(int value) => new(BitConverter.GetBytes(value));

    [Fact]
    public void 格式缺失_回退私有IsCut()
    {
        var (returned, isMove) = Read(new FakeDataObject());
        Assert.False(returned);
        Assert.False(isMove);
    }

    [Fact]
    public void MOVE语义_识别为移动()
    {
        var data = new FakeDataObject();
        data.Set(Format, Dword(Move));
        var (returned, isMove) = Read(data);
        Assert.True(returned);
        Assert.True(isMove);
    }

    [Fact]
    public void COPY语义_识别为复制()
    {
        var data = new FakeDataObject();
        data.Set(Format, Dword(Copy));
        var (returned, isMove) = Read(data);
        Assert.True(returned);
        Assert.False(isMove);
    }

    [Fact]
    public void byte数组形式同样接受()
    {
        var data = new FakeDataObject();
        data.Set(Format, BitConverter.GetBytes(Move));
        var (returned, isMove) = Read(data);
        Assert.True(returned);
        Assert.True(isMove);
    }

    [Fact]
    public void 长度不足4字节_视为损坏()
    {
        var data = new FakeDataObject();
        data.Set(Format, new MemoryStream(new byte[] { Move, 0 }));
        var (returned, isMove) = Read(data);
        Assert.False(returned);
        Assert.False(isMove);
    }

    [Fact]
    public void 不支持的数据类型_视为损坏()
    {
        var data = new FakeDataObject();
        data.Set(Format, "not a stream");
        var (returned, isMove) = Read(data);
        Assert.False(returned);
    }

    [Fact]
    public void 读取抛异常_不向外传播()
    {
        var data = new FakeDataObject();
        data.Set(Format, Dword(Move));
        data.ThrowOn(Format);
        var (returned, isMove) = Read(data);
        Assert.False(returned);
        Assert.False(isMove);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    public void 其它DROPEFFECT取值按复制处理(int effect)
    {
        var data = new FakeDataObject();
        data.Set(Format, Dword(effect));
        var (returned, isMove) = Read(data);
        Assert.True(returned);
        Assert.False(isMove);
    }
}

public class FileItemCommandCanExecuteTests
{
    private static FileItemCommand Create(List<FileListViewItem> items)
    {
        WpfTestHost.EnsureInitialized();
        return new FileItemCommand { SelectedItemsProvider = () => items };
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("RunAs")]
    [InlineData("OpenInNewTab")]
    [InlineData("OpenInNewWindow")]
    [InlineData("OpenDirectory")]
    [InlineData("CopyAsPath")]
    [InlineData("Cut")]
    [InlineData("Copy")]
    [InlineData("Rename")]
    [InlineData("Delete")]
    [InlineData("Edit")]
    [InlineData("Unzip")]
    public void 需要选中项的命令_无选中时不可用(string command)
    {
        Assert.False(Create(new List<FileListViewItem>()).CanExecute(command));
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("Copy")]
    [InlineData("Delete")]
    public void 需要选中项的命令_有选中时可用(string command)
    {
        var items = new List<FileListViewItem> { new TestFileSystemItem(@"C:\a.txt", "a.txt") };
        Assert.True(Create(items).CanExecute(command));
    }

    [Theory]
    [InlineData("Paste")]
    [InlineData("Terminal")]
    [InlineData("Properties")]
    [InlineData("ShowMore")]
    [InlineData("CompressZip")]
    public void 针对当前目录的命令_无需选中项(string command)
    {
        Assert.True(Create(new List<FileListViewItem>()).CanExecute(command));
    }

    [Fact]
    public void 未知参数默认可用()
    {
        Assert.True(Create(new List<FileListViewItem>()).CanExecute(null));
        Assert.True(Create(new List<FileListViewItem>()).CanExecute(42));
    }

    [Fact]
    public void 选中项提供者返回null_视为无选中()
    {
        WpfTestHost.EnsureInitialized();
        var command = new FileItemCommand { SelectedItemsProvider = () => null };
        Assert.False(command.CanExecute("Copy"));
        Assert.True(command.CanExecute("Paste"));
    }

    [Fact]
    public void 选中项提供者抛异常_返回false不崩溃()
    {
        WpfTestHost.EnsureInitialized();
        var command = new FileItemCommand
        {
            SelectedItemsProvider = () => throw new InvalidOperationException("选择集合不可用")
        };
        Assert.False(command.CanExecute("Copy"));
    }
}
