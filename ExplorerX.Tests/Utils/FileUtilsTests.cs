using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using Xunit;

namespace ExplorerX.Tests.Utils;

/// <summary>临时目录夹具：每个用例独立目录，用例结束递归删除。</summary>
internal sealed class TempDirectory : IDisposable
{
    public string Root { get; }

    public TempDirectory()
    {
        Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ExplorerX.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string CreateFile(string relativePath)
    {
        var full = System.IO.Path.Combine(Root, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "x");
        return full;
    }

    public string CreateDir(string relativePath)
    {
        var full = System.IO.Path.Combine(Root, relativePath);
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, true);
            }
        }
        catch
        {
            // 清理失败不影响测试结论
        }
    }
}

public class FileUtilsFormatByteSizeTests
{
    [Fact]
    public void 负数返回空串()
    {
        Assert.Equal(string.Empty, FileUtils.FormatByteSize(-1));
        Assert.Equal(string.Empty, FileUtils.FormatByteSize(long.MinValue));
    }

    [Theory]
    [InlineData(0, "0 byte")]
    [InlineData(1, "1 byte")]
    [InlineData(2, "2.0 bytes")]
    [InlineData(999, "999.0 bytes")]
    public void 零与个位数按字节输出(long bytes, string expected)
    {
        Assert.Equal(expected, FileUtils.FormatByteSize(bytes));
    }

    [Theory]
    [InlineData(1024L, "1.0 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(1048576L, "1.0 MB")]
    [InlineData(1073741824L, "1.0 GB")]
    [InlineData(1099511627776L, "1.0 TB")]
    [InlineData(1125899906842624L, "1.0 PB")]
    [InlineData(1152921504606846976L, "1.0 EB")]
    public void 整单位换算(long bytes, string expected)
    {
        Assert.Equal(expected, FileUtils.FormatByteSize(bytes));
    }

    [Fact]
    public void 千进位边界自动升一级单位()
    {
        // 1000 bytes 若按 KB 显示会得到 "1000.0 bytes"，实现会进位到 0.98 KB -> 四舍五入 1.0 KB
        Assert.Equal("1.0 KB", FileUtils.FormatByteSize(1000));
        // 1MB-1 落在 "1024.0 KB" 边界，同样进位到 MB
        Assert.Equal("1.0 MB", FileUtils.FormatByteSize(1024 * 1024 - 1));
        Assert.Equal("999.0 KB", FileUtils.FormatByteSize(1024 * 999));
    }

    [Fact]
    public void 结果不受当前区域影响()
    {
        var original = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            // 德语区小数点为逗号；实现显式使用 InvariantCulture，必须仍是点号
            Assert.Equal("1.5 KB", FileUtils.FormatByteSize(1536));
            Assert.DoesNotContain(",", FileUtils.FormatByteSize(1536 * 1024));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    [Fact]
    public void 极大值不越界()
    {
        var text = FileUtils.FormatByteSize(long.MaxValue);
        Assert.EndsWith(" EB", text);
    }
}

public class FileUtilsExtensionTests
{
    [Theory]
    [InlineData("a.exe", true)]
    [InlineData("C:\\a.bat", true)]
    [InlineData("C:\\Windows\\System32\\cmd.com", true)]
    [InlineData("C:\\x.CMD", true)]
    [InlineData("C:\\x.Exe", true)]
    [InlineData("a.txt", false)]
    [InlineData("a.exe.txt", false)]
    [InlineData("C:\\folder.exe\\file.txt", false)]
    [InlineData("", false)]
    public void IsExecutable_按扩展名且忽略大小写(string path, bool expected)
    {
        Assert.Equal(expected, FileUtils.IsExecutable(path));
    }

    [Fact]
    public void IsExecutable_短路径不再漏判()
    {
        // 原实现 "长度 > 7" 导致 a.exe 漏判，回归保护
        Assert.True(FileUtils.IsExecutable("a.exe"));
        Assert.True(FileUtils.IsExecutable("C:\\a.exe"));
    }

    [Fact]
    public void IsExecutable_null返回false()
    {
        Assert.False(FileUtils.IsExecutable(null!));
    }

    [Theory]
    [InlineData("a.txt", true)]
    [InlineData("a.log", true)]
    [InlineData("a.ini", true)]
    [InlineData("a.inf", true)]
    [InlineData("a.cmd", true)]
    [InlineData("a.bat", true)]
    [InlineData("a.ps1", true)]
    [InlineData("a.TXT", true)]
    [InlineData("a.docx", false)]
    [InlineData("a", false)]
    [InlineData("", false)]
    public void IsEditable_可编辑文本扩展名(string path, bool expected)
    {
        Assert.Equal(expected, FileUtils.IsEditable(path));
    }

    [Fact]
    public void IsEditable_null返回false()
    {
        Assert.False(FileUtils.IsEditable(null!));
    }
}

public class FileUtilsProhibitedNameTests
{
    [Fact]
    public void null文件名非法()
    {
        Assert.True(FileUtils.IsProhibitedFileName(null, out var msg));
        Assert.False(string.IsNullOrEmpty(msg));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void 空白文件名非法(string name)
    {
        Assert.True(FileUtils.IsProhibitedFileName(name, out var msg));
        Assert.False(string.IsNullOrEmpty(msg));
    }

    [Theory]
    [InlineData("abc.")]
    [InlineData("a.")]
    public void 以点结尾非法(string name)
    {
        Assert.True(FileUtils.IsProhibitedFileName(name, out _));
    }

    [Theory]
    [InlineData("con")]
    [InlineData("CON")]
    [InlineData("Con")]
    [InlineData("prn")]
    [InlineData("aux")]
    [InlineData("nul")]
    [InlineData("com1")]
    [InlineData("COM9")]
    [InlineData("lpt1")]
    [InlineData("LPT9")]
    [InlineData("CON.txt")]
    [InlineData("nul.log")]
    public void 系统保留名非法(string name)
    {
        Assert.True(FileUtils.IsProhibitedFileName(name, out _));
    }

    [Theory]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a:b")]
    [InlineData("a\"b")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a|b")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    [InlineData("a\u0001b")]
    [InlineData("a\u001fb")]
    public void 非法字符与控制字符被拒绝(string name)
    {
        Assert.True(FileUtils.IsProhibitedFileName(name, out var msg));
        Assert.False(string.IsNullOrEmpty(msg));
    }

    [Theory]
    [InlineData("normal.txt")]
    [InlineData("中文文件名.txt")]
    [InlineData("a b.txt")]
    [InlineData(".gitignore")]
    [InlineData("con1")]
    [InlineData("com10")]
    [InlineData("a.b.c")]
    [InlineData("abc ")]
    public void 合法文件名通过(string name)
    {
        Assert.False(FileUtils.IsProhibitedFileName(name, out var msg));
        Assert.Null(msg);
    }

    [Fact]
    public void 校验函数_合法与非法返回值与消息()
    {
        var ok = FileUtils.FileNameVerifyFunc("ok.txt");
        Assert.True(ok.Data);
        Assert.Null(ok.Message);

        var bad = FileUtils.FileNameVerifyFunc("bad?.txt");
        Assert.False(bad.Data);
        Assert.False(string.IsNullOrEmpty(bad.Message));

        Assert.False(FileUtils.FileNameVerifyFuncNoMsg(string.Empty).Data);
        Assert.True(FileUtils.FileNameVerifyFuncNoMsg("ok.txt").Data);
    }
}

public class FileUtilsNewNameTests
{
    [Fact]
    public void 目录无同名时原样返回()
    {
        using var dir = new TempDirectory();
        Assert.Equal("2.txt", FileUtils.GetNewFileName(dir.Root, "2.txt"));
    }

    [Fact]
    public void 依次追加序号()
    {
        using var dir = new TempDirectory();
        dir.CreateFile("2.txt");
        Assert.Equal("2 (1).txt", FileUtils.GetNewFileName(dir.Root, "2.txt"));

        dir.CreateFile("2 (1).txt");
        Assert.Equal("2 (2).txt", FileUtils.GetNewFileName(dir.Root, "2.txt"));
    }

    [Fact]
    public void 同名文件夹也参与重名判定()
    {
        using var dir = new TempDirectory();
        dir.CreateDir("新建文件夹");
        Assert.Equal("新建文件夹 (1)", FileUtils.GetNewFileName(dir.Root, "新建文件夹"));
    }

    [Fact]
    public void 重名判定忽略大小写()
    {
        using var dir = new TempDirectory();
        dir.CreateFile("New.txt");
        Assert.Equal("new (1).txt", FileUtils.GetNewFileName(dir.Root, "new.txt"));
    }

    [Fact]
    public void 无扩展名文件追加序号()
    {
        using var dir = new TempDirectory();
        dir.CreateFile("abc");
        Assert.Equal("abc (1)", FileUtils.GetNewFileName(dir.Root, "abc"));
    }
}

public class FileUtilsZipTests
{
    [Fact]
    public void 单文件压缩_使用文件名去扩展名()
    {
        using var dir = new TempDirectory();
        var file = dir.CreateFile("note.txt");
        var path = FileUtils.BuildUniqueZipPath(dir.Root, new[] { file });
        Assert.Equal(Path.Combine(dir.Root, "note.zip"), path);
    }

    [Fact]
    public void 单文件双扩展名_只去最后一段()
    {
        using var dir = new TempDirectory();
        var file = dir.CreateFile("a.tar.gz");
        var path = FileUtils.BuildUniqueZipPath(dir.Root, new[] { file });
        Assert.Equal(Path.Combine(dir.Root, "a.tar.zip"), path);
    }

    [Fact]
    public void 多文件压缩_使用目录名()
    {
        using var dir = new TempDirectory();
        var path = FileUtils.BuildUniqueZipPath(dir.Root, new[] { dir.CreateFile("a.txt"), dir.CreateFile("b.txt") });
        Assert.Equal(Path.Combine(dir.Root, new DirectoryInfo(dir.Root).Name + ".zip"), path);
    }

    [Fact]
    public void 目标已存在时追加序号()
    {
        using var dir = new TempDirectory();
        var file = dir.CreateFile("note.txt");
        dir.CreateFile("note.zip");
        Assert.Equal(Path.Combine(dir.Root, "note (2).zip"), FileUtils.BuildUniqueZipPath(dir.Root, new[] { file }));

        dir.CreateFile("note (2).zip");
        Assert.Equal(Path.Combine(dir.Root, "note (3).zip"), FileUtils.BuildUniqueZipPath(dir.Root, new[] { file }));
    }

    [Fact]
    public void 同名目录也视为冲突()
    {
        using var dir = new TempDirectory();
        var file = dir.CreateFile("note.txt");
        dir.CreateDir("note.zip");
        Assert.Equal(Path.Combine(dir.Root, "note (2).zip"), FileUtils.BuildUniqueZipPath(dir.Root, new[] { file }));
    }

    [Fact]
    public void 文件名为空时回退Archive()
    {
        using var dir = new TempDirectory();
        var path = FileUtils.BuildUniqueZipPath(dir.Root, new[] { string.Empty });
        Assert.Equal(Path.Combine(dir.Root, "Archive.zip"), path);
    }

    [Fact]
    public void 压缩单个文件_条目名保留文件名()
    {
        using var dir = new TempDirectory();
        var file = dir.CreateFile("hello.txt");
        var zipPath = Path.Combine(dir.Root, "out.zip");

        FileUtils.CompressToZip(new[] { file }, zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("hello.txt", entry.FullName);
    }

    [Fact]
    public void 压缩目录_条目保留目录层级()
    {
        using var dir = new TempDirectory();
        var sub = dir.CreateDir("sub");
        File.WriteAllText(Path.Combine(sub, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(sub, "inner"));
        File.WriteAllText(Path.Combine(sub, "inner", "b.txt"), "b");
        var zipPath = Path.Combine(dir.Root, "out.zip");

        FileUtils.CompressToZip(new[] { sub }, zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        var names = zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "sub/a.txt", "sub/inner/b.txt" }, names);
    }

    [Fact]
    public void 压缩空目录_写入目录条目()
    {
        using var dir = new TempDirectory();
        var empty = dir.CreateDir("empty");
        var zipPath = Path.Combine(dir.Root, "out.zip");

        FileUtils.CompressToZip(new[] { empty }, zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("empty/", entry.FullName);
    }

    [Fact]
    public void 压缩目录_保留嵌套空目录()
    {
        using var dir = new TempDirectory();
        var sub = dir.CreateDir("sub");
        Directory.CreateDirectory(Path.Combine(sub, "nested", "empty"));
        File.WriteAllText(Path.Combine(sub, "file.txt"), "content");
        var zipPath = Path.Combine(dir.Root, "out.zip");

        FileUtils.CompressToZip(new[] { sub }, zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Contains(zip.Entries, entry => entry.FullName == "sub/nested/empty/");
        Assert.Contains(zip.Entries, entry => entry.FullName == "sub/file.txt");
    }

    [Fact]
    public void 源不存在时不生成误导性的空压缩包()
    {
        using var dir = new TempDirectory();
        var zipPath = Path.Combine(dir.Root, "out.zip");
        Assert.Throws<FileNotFoundException>(() => FileUtils.CompressToZip(new[] { Path.Combine(dir.Root, "missing.txt") }, zipPath));
        Assert.False(File.Exists(zipPath));
    }

    [Fact]
    public void 目标压缩包已存在时保留原内容()
    {
        using var dir = new TempDirectory();
        var source = dir.CreateFile("source.txt");
        var zipPath = Path.Combine(dir.Root, "out.zip");
        File.WriteAllText(zipPath, "original");

        Assert.Throws<IOException>(() => FileUtils.CompressToZip(new[] { source }, zipPath));
        Assert.Equal("original", File.ReadAllText(zipPath));
    }
}

public class FileUtilsTextFileTests
{
    private static string WriteBytes(TempDirectory dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir.Root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void 文件不存在返回false且编码为null()
    {
        Assert.False(FileUtils.IsTextFile(out var encoding, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt")));
        Assert.Null(encoding);
    }

    [Fact]
    public void 空文件视为文本()
    {
        using var dir = new TempDirectory();
        var path = WriteBytes(dir, "empty.txt", Array.Empty<byte>());
        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.NotNull(encoding);
    }

    [Fact]
    public void UTF8无BOM识别为UTF8()
    {
        using var dir = new TempDirectory();
        var path = WriteBytes(dir, "a.txt", new UTF8Encoding(false).GetBytes("hello 中文"));
        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.Equal(Encoding.UTF8, encoding);
    }

    [Fact]
    public void UTF8带BOM识别为UTF8()
    {
        using var dir = new TempDirectory();
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("hello")).ToArray();
        var path = WriteBytes(dir, "a.txt", bytes);
        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.Equal(Encoding.UTF8, encoding);
    }

    [Fact]
    public void UTF16LE带BOM识别为Unicode()
    {
        using var dir = new TempDirectory();
        var bytes = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("hello")).ToArray();
        var path = WriteBytes(dir, "a.txt", bytes);
        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.Equal(Encoding.Unicode, encoding);
    }

    [Fact]
    public void UTF16BE带BOM识别为大端Unicode()
    {
        using var dir = new TempDirectory();
        var bytes = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes("hello")).ToArray();
        var path = WriteBytes(dir, "a.txt", bytes);
        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.Equal(Encoding.BigEndianUnicode, encoding);
    }

    [Fact]
    public void UTF32BE带BOM识别为大端UTF32()
    {
        // v1.4.7（F-003）修复：00 00 FE FF 是 UTF-32 BE 的 BOM，识别为大端 UTF-32（原误映射为小端
        // Encoding.UTF32 → 解码不匹配 → 被误判为非文本）。此处由"已知缺陷"用例改为正向断言。
        using var dir = new TempDirectory();
        var bytes = new byte[] { 0x00, 0x00, 0xFE, 0xFF }.Concat(new UTF32Encoding(true, false).GetBytes("hi")).ToArray();
        var path = WriteBytes(dir, "a.txt", bytes);
        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.Equal(new UTF32Encoding(true, true), encoding);
    }

    [Fact]
    public void UTF32LE带BOM识别为UTF32()
    {
        // v1.4.7（F-003）修复：FF FE 00 00 是 UTF-32 LE 的 BOM，必须按 4 字节精确判定，
        // 不能再被 2 字节的 FF FE（UTF-16LE）分支抢走。此处由"已知缺陷"用例改为正向断言。
        using var dir = new TempDirectory();
        var bytes = Encoding.UTF32.GetPreamble().Concat(Encoding.UTF32.GetBytes("hi")).ToArray();
        var path = WriteBytes(dir, "a.txt", bytes);
        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.Equal(Encoding.UTF32, encoding);
    }

    [Fact]
    public void GBK中文文本回退系统ANSI仍判为文本()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);
        using var dir = new TempDirectory();
        var path = WriteBytes(dir, "gbk.txt", gbk.GetBytes("中文内容"));

        Assert.True(FileUtils.IsTextFile(out var encoding, path));
        Assert.NotNull(encoding);
        Assert.NotEqual(Encoding.UTF8, encoding);
    }

    [Fact]
    public void 含非法字节的二进制序列判为非文本()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // v1.4.7（F-004）修复：无 BOM 时 UTF-8 严格解码失败 → 回退系统 ANSI（CP936）。CP936 把
        // 0xFF 等字节按码表映射成私用区字符（严格解码不报错、回写字节也一致），故补救是
        // "已解码文本的控制字符比例判定"：该串解出 4 个 0x00–0x03 控制字符（占比 > 10%）→ 判非文本。
        // 原实现靠"回写比对"兜底被 CP936 私有区映射绕过 → 该二进制串曾被误判为文本。
        // 此处由"已知缺陷"用例改为正向断言。
        var original = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("zh-CN");
            using var dir = new TempDirectory();
            var path = WriteBytes(dir, "a.bin", new byte[] { 0x00, 0x01, 0x02, 0x03, 0x80, 0x81, 0x82, 0xFF });
            Assert.False(FileUtils.IsTextFile(out _, path));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    [Fact]
    public void 非法UTF16序列判为非文本()
    {
        // BOM 指明 UTF-16 LE，但内容是孤立的高位代理 0xD800（非法），解码产生替换字符，回写比对失败
        using var dir = new TempDirectory();
        var path = WriteBytes(dir, "bad.txt", new byte[] { 0xFF, 0xFE, 0x00, 0xD8, 0x41, 0x00 });
        Assert.False(FileUtils.IsTextFile(out var encoding, path));
        Assert.Equal(Encoding.Unicode, encoding);
    }
}

public class FileUtilsPathTests
{
    [Theory]
    [InlineData(@"C:\dir\file.txt", @"C:\dir")]
    [InlineData(@"C:\dir\sub\file.txt", @"C:\dir\sub")]
    [InlineData(@"C:\a", @"C:\")]
    public void GetFileLocation_普通文件返回父目录(string path, string expected)
    {
        Assert.Equal(expected, FileUtils.GetFileLocation(path));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData("ab")]
    [InlineData("")]
    public void GetFileLocation_路径过短返回null(string path)
    {
        Assert.Null(FileUtils.GetFileLocation(path));
    }

    [Fact]
    public void FindFileLocation_已存在文件原样返回()
    {
        using var dir = new TempDirectory();
        var file = dir.CreateFile("a.txt");
        Assert.Equal(file, FileUtils.FindFileLocation(file));
    }

    [Fact]
    public void FindFileLocation_null返回null()
    {
        Assert.Null(FileUtils.FindFileLocation(null));
    }

    [Fact]
    public void GetFileTypeDescription_空输入返回null()
    {
        Assert.Null(FileUtils.GetFileTypeDescription(string.Empty));
        Assert.Null(FileUtils.GetFileTypeDescription(null!));
    }

    [Fact]
    public void GetFileTypeDescription_txt可取得描述()
    {
        // 走 SHGetFileInfo + USEFILEATTRIBUTES，不依赖磁盘上的真实文件
        var desc = FileUtils.GetFileTypeDescription(".txt");
        Assert.False(string.IsNullOrWhiteSpace(desc));
        // 第二次命中进程内缓存，结果应一致
        Assert.Equal(desc, FileUtils.GetFileTypeDescription(".txt"));
    }

    [Theory]
    [InlineData("abc", "\"abc\"")]
    [InlineData(@"C:\dir\a.txt", "\"C:\\dir\\a.txt\"")]
    [InlineData(@"C:\my dir\a.txt", "\"C:\\my dir\\a.txt\"")]
    [InlineData("", "\"\"")]
    public void QuoteCommandLineArgument_普通路径加引号(string path, string expected)
    {
        Assert.Equal(expected, FileUtils.QuoteCommandLineArgument(path));
    }

    [Fact]
    public void QuoteCommandLineArgument_结尾反斜杠翻倍()
    {
        Assert.Equal("\"C:\\dir\\\\\"", FileUtils.QuoteCommandLineArgument(@"C:\dir\"));
        Assert.Equal("\"C:\\\\\"", FileUtils.QuoteCommandLineArgument(@"C:\"));
        Assert.Equal("\"C:\\\\\\\\\\\\\\\\\"", FileUtils.QuoteCommandLineArgument(@"C:\\\\"));
    }

    [Fact]
    public void FileOperation_空源抛ArgumentException()
    {
        Assert.Throws<ArgumentException>(() => FileUtils.FileOperation(FileOpType.Delete, Array.Empty<string>()));
    }

    [Fact]
    public void FileOperation_目标数量不匹配抛ArgumentException()
    {
        Assert.Throws<ArgumentException>(() => FileUtils.FileOperation(FileOpType.Copy, new[] { "a" }, Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() => FileUtils.FileOperation(FileOpType.Copy, new[] { "a" }, null!));
    }
}
