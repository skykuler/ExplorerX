using System;
using System.Text.RegularExpressions;
using ExplorerX.Utils;
using FsCheck;
using FsCheck.Xunit;

namespace ExplorerX.Tests.Utils;

/// <summary>
/// 基于 FsCheck 的属性测试：用随机输入验证纯函数的"不变式"，
/// 覆盖手写用例难以枚举的输入空间（极大值、随机反斜杠、随机 Unicode）。
/// </summary>
public class FileUtilsPropertyTests
{
    private static readonly Regex UnitSuffix = new(" (bytes|KB|MB|GB|TB|PB|EB|ZB|YB)$", RegexOptions.Compiled);

    [Property(MaxTest = 300)]
    public bool FormatByteSize_非负输入总是带单位后缀(long value)
    {
        if (value < 0)
        {
            return true;   // 负数走"返回空串"分支，由手写用例覆盖
        }

        var text = FileUtils.FormatByteSize(value);
        return text.EndsWith("byte", StringComparison.Ordinal) || UnitSuffix.IsMatch(text);
    }

    [Property(MaxTest = 300)]
    public bool FormatByteSize_非负输入永不为空(long value)
    {
        return value < 0 || FileUtils.FormatByteSize(value).Length > 0;
    }

    [Property(MaxTest = 300)]
    public bool QuoteCommandLineArgument_首尾成对引号且结尾反斜杠为偶数(string? path)
    {
        if (path == null)
        {
            return true;
        }

        var quoted = FileUtils.QuoteCommandLineArgument(path);
        if (quoted.Length < 2 || !quoted.StartsWith("\"", StringComparison.Ordinal) || !quoted.EndsWith("\"", StringComparison.Ordinal))
        {
            return false;
        }

        var inner = quoted.Substring(1, quoted.Length - 2);
        var trailingBackslashes = inner.Length - inner.TrimEnd('\\').Length;
        return trailingBackslashes % 2 == 0;
    }

    [Property(MaxTest = 200)]
    public bool IsProhibitedFileName_与Inverse一致(NonNull<string> name)
    {
        var prohibited = FileUtils.IsProhibitedFileName(name.Get, out var msg);
        // 合法时 msg 必须为 null；非法时必须给出消息
        return prohibited ? !string.IsNullOrEmpty(msg) : msg == null;
    }
}
