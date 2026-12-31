using System.IO;

namespace ExplorerX.Utils;

public record FileSystemChangeEvent(WatcherChangeTypes ChangeType, string FullPath, string? OldFullPath = null) {
	public WatcherChangeTypes ChangeType { get; } = ChangeType;

	/// <summary>
	/// 发生更改的文件的完整路径（重命名事件中为**新**路径）
	/// </summary>
	public string FullPath { get; } = FullPath;

	/// <summary>
	/// 重命名事件中的**旧**路径；其它事件为 null。
	/// 列表需要据此移除旧条目，否则重命名后会出现"新旧名并存"的幽灵项。
	/// </summary>
	public string? OldFullPath { get; } = OldFullPath;
}
