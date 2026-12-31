using System;
using ExplorerX.Models;

namespace ExplorerX.Tests.Infrastructure;

/// <summary>
/// 可自由构造的 <see cref="FileSystemItem"/> 测试替身：
/// 不触发任何磁盘 IO（LoadAttributes/LoadIcon 为空实现），日期通过 PresetTimestamps 直接预填。
/// </summary>
internal sealed class TestFileSystemItem : FileSystemItem
{
    public TestFileSystemItem(
        string fullPath,
        string name,
        bool isFolder = false,
        DateTime? dateModified = null,
        DateTime? dateCreated = null)
        : base(fullPath, name, isFolder, LoadDetailsOptions.Default)
    {
        // 基类构造函数只用 isFolder 选择默认图标，不会写 IsFolder 字段（真实场景由 LoadAttributes 写入）
        IsFolder = isFolder;
        PresetTimestamps(dateModified ?? DateTime.MinValue, dateCreated ?? DateTime.MinValue);
    }

    public override string DisplayText => Name;

    public new string? Type
    {
        get => base.Type;
        set => base.Type = value;
    }

    public new long FileSize
    {
        get => base.FileSize;
        set => base.FileSize = value;
    }

    public new bool IsFolder
    {
        get => base.IsFolder;
        set => base.IsFolder = value;
    }

    protected override void LoadAttributes()
    {
    }

    protected override void LoadIcon()
    {
    }
}

/// <summary>
/// 非文件系统项（无日期概念）的测试替身，用于验证按日期排序时"排到最后"的约定。
/// </summary>
internal sealed class TestPlainListItem : FileListViewItem
{
    public TestPlainListItem(string fullPath, string name, bool isFolder = false)
        : base(fullPath, name, isFolder, LoadDetailsOptions.Default)
    {
    }

    public override string DisplayText => Name;

    public new string? Type
    {
        get => base.Type;
        set => base.Type = value;
    }

    public new long FileSize
    {
        get => base.FileSize;
        set => base.FileSize = value;
    }

    public override string? GetRenameName() => Name;

    protected override bool InternalRename(string newName) { Name = newName; return true; }

    protected override void LoadAttributes()
    {
    }

    protected override void LoadIcon()
    {
    }
}
