using System.IO;
using System.IO.Compression;

namespace ExplorerX.Models;

/// <summary>
/// zip 条目的隐藏/系统属性过滤（v1.4.7 PF-044：合并 ZipFolderItem 与 FolderOnlyItem 两处重复判断）。
/// </summary>
internal static class ZipEntryFilter {
	/// <summary>
	/// 按"显示隐藏文件/显示受保护的系统文件"设置判断该条目是否应被跳过。
	/// zip 条目的属性来自 ExternalAttributes（与 Windows 资源管理器口径一致）。
	/// </summary>
	public static bool IsExcluded(ZipArchiveEntry entry, bool showHidden, bool showSystem) {
		var attributes = (FileAttributes)entry.ExternalAttributes;
		if (attributes.HasFlag(FileAttributes.System) && !showSystem) {
			return true;
		}
		if (attributes.HasFlag(FileAttributes.Hidden) && !showHidden) {
			return true;
		}
		return false;
	}
}
