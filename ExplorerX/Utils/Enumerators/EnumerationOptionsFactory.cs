using System.IO;

namespace ExplorerX.Utils.Enumerators;

/// <summary>
/// 目录枚举选项的共享构造（v1.4.7 PF-044：合并 FileSystemItemEnumerator / FolderOnlyItemEnumerator 两份 GetEnumerationOptions）。
/// </summary>
internal static class EnumerationOptionsFactory {
	/// <summary>
	/// 按设置构造枚举选项：开启"显示隐藏文件"时不再跳过 Hidden，开启"显示受保护的系统文件"时不再跳过 System。
	/// </summary>
	public static EnumerationOptions Create() {
		var options = new EnumerationOptions();
		if (Settings.Current[Settings.CommonSettings.ShowHiddenFilesAndFolders].AsBoolean()) {
			options.AttributesToSkip ^= FileAttributes.Hidden;
		}
		if (Settings.Current[Settings.CommonSettings.ShowProtectedSystemFilesAndFolders].AsBoolean()) {
			options.AttributesToSkip ^= FileAttributes.System;
		}
		return options;
	}
}
