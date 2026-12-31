using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using ExplorerX.Utils;

namespace ExplorerX.Models;

public class ZipFileItem : FileItem {
	public string ZipPath { get; }

	public ZipArchive ZipArchive => zipArchiveEntry.Archive;

	private readonly ZipArchiveEntry zipArchiveEntry;
	private readonly string extension;

	public ZipFileItem(ZipArchiveEntry zipArchiveEntry, string zipPath) {
		ZipPath = zipPath;
		this.zipArchiveEntry = zipArchiveEntry;
		DateModified = zipArchiveEntry.LastWriteTime.DateTime;
		FullPath = zipPath + '\\' + zipArchiveEntry.FullName.Replace('/', '\\');
		Name = zipArchiveEntry.Name;
		FileSize = zipArchiveEntry.Length;
		extension = Path.GetExtension(zipArchiveEntry.Name);
	}

	protected override void LoadAttributes() {
		Type = FileUtils.GetFileTypeDescription(extension);
	}

	protected override void LoadIcon() {
		Icon = IconHelper.GetSmallIcon(extension, true);
	}

	/// <summary>
	/// 提取文件
	/// </summary>
	/// <param name="path">目标目录</param>
	/// <param name="relativePath">true表示按照相对目录解压，false表示直接解压到根目录</param>
	/// <returns>解压的路径</returns>
	public string Extract(string path, bool relativePath) {
		var entryName = relativePath ? zipArchiveEntry.FullName.Replace('/', Path.DirectorySeparatorChar) : zipArchiveEntry.Name;
		// Zip Slip 防护（B4A-09）：条目名含 ".."、绝对路径或盘符时，规范化后会落到目标目录之外，
		// 先规范化再校验。rootPath + 分隔符的前缀比较同时防止 "/foo" 前缀匹配 "/foobar" 的绕过
		var destFilePath = Path.GetFullPath(Path.Combine(path, entryName));
		var rootPath = Path.GetFullPath(path);
		// v1.2.9：TrimEnd 规范化——rootPath 本身带尾分隔符（如提取到 "D:\"）时，
		// "rootPath + 分隔符" 会变成双分隔符导致前缀校验恒失真、合法条目被误判越界抛异常
		if (!destFilePath.StartsWith(rootPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) {
			// 越界条目：抛异常由调用方捕获记日志（唯一调用点 FileItemCommand 的 Task.Run 内有
			// try/catch + ILoggerService.Exception），不会崩溃；规格中的 return; 不适用——
			// 本方法返回 string（调用方直接交给 OpenFile），返回 null 会在下游引发不可读的空引用
			throw new InvalidOperationException("Zip entry escapes destination directory: " + zipArchiveEntry.FullName);
		}
		zipArchiveEntry.ExtractToFile(destFilePath);
		return destFilePath;
	}
}

public class ZipFolderItem : FolderItem, IDisposable {
	private readonly ZipArchive zipArchive;
	private readonly string zipPath;
	private readonly string relativePath;  // 不能以\结尾
	private bool hasItems;

	/// <summary>
	/// 初始化ZipFolderItem，仅供在在外部使用，一旦初始化就会打开一个文件流
	/// </summary>
	/// <param name="fullPath">一定以\结尾，如F:\test.zip\</param>
	/// <param name="zipPath">如F:\test.zip</param>
	// v1.2.9：B4A-48 —— 编码统一走 FileUtils.ZipEntryEncoding：UTF-8 标志条目按标志解码（不受此参数影响），
	// 无标志条目回退 GBK；与 FolderOnlyItem / ExtractZipWindow 共用同一策略（实验证实标志优先）
	public ZipFolderItem(string fullPath, string zipPath) : this(ZipFile.Open(zipPath, ZipArchiveMode.Read, FileUtils.ZipEntryEncoding), fullPath, zipPath) { }

	private ZipFolderItem(ZipArchiveEntry zipArchiveEntry, string fullPath, string zipPath) : this(zipArchiveEntry.Archive, fullPath, zipPath) {
		DateModified = zipArchiveEntry.LastWriteTime.DateTime;
	}

	/// <summary>
	/// fullPath形如F:\123.zip\444
	/// zipPath形如F:\123.zip
	/// </summary>
	/// <param name="zipArchive"></param>
	/// <param name="fullPath"></param>
	/// <param name="zipPath"></param>
	// 用 (fullPath, options) 基类构造函数：zip 内路径没有真实的 DirectoryInfo，
	// 原实现传 null 给 DirectoryInfo 版本会在取 directoryInfo.FullName 时抛 NullReferenceException
	private ZipFolderItem(ZipArchive zipArchive, string fullPath, string zipPath) : base(fullPath, LoadDetailsOptions.Default) {
		Debug.Assert(fullPath.StartsWith(zipPath));
		this.zipArchive = zipArchive;
		FullPath = fullPath;
		relativePath = fullPath[zipPath.Length..].TrimStart('\\');
		Name = Path.GetFileName(relativePath == string.Empty ? zipPath : relativePath);
		IsFolder = true;
		FileSize = -1;
		Type = "Folder".L();
		// v1.4.7（F-017）：zip 内目录不存在可写的文件系统路径——显式只读（原恒 false，放行了不可用的编辑命令）
		IsReadonly = true;
		this.zipPath = zipPath;
	}

	protected override void LoadAttributes() { }  // TODO

	protected override void LoadIcon() {
		// 图标判定与 FolderOnlyItem（侧边栏 zip 树）共用同一个方法，避免两处逻辑漂移
		Icon = GetZipEntryIcon(relativePath == string.Empty, hasItems);
	}

	public override List<FileListViewItem> EnumerateItems(string? selectedPath, in LoadDetailsOptions options, out FileListViewItem? selectedItem, CancellationToken token) {
		var showHidden = Settings.Current[Settings.CommonSettings.ShowHiddenFilesAndFolders].AsBoolean();
		var showSystem = Settings.Current[Settings.CommonSettings.ShowProtectedSystemFilesAndFolders].AsBoolean();

		selectedItem = null;
		var list = new List<FileListViewItem>();
		// 文件夹名→项 映射：原 foreach 线性扫描 list 判重，大 zip 目录 O(n²)
		var folderMap = new Dictionary<string, ZipFolderItem>(StringComparer.OrdinalIgnoreCase);
		var slashRelativePath = relativePath.Replace('\\', '/');
		if (slashRelativePath.Length > 0 && !slashRelativePath.EndsWith('/')) {
			slashRelativePath += '/';
		}
		foreach (var entry in zipArchive.Entries) {
			if (token.IsCancellationRequested) {
				return list;
			}
			// v1.4.7（PF-044）：隐藏/系统属性过滤与 FolderOnlyItem 共用 ZipEntryFilter
			if (ZipEntryFilter.IsExcluded(entry, showHidden, showSystem)) {
				continue;
			}
			var entryName = entry.FullName;
			if (entryName.Length <= slashRelativePath.Length || !entryName.StartsWith(slashRelativePath, StringComparison.Ordinal)) {
				continue;
			}
			var indexOfSlash = entryName.IndexOf('/', relativePath.Length + 1);
			if (indexOfSlash != -1) {
				var folderName = entryName[relativePath.Length..indexOfSlash].TrimStart('/');
				if (folderMap.TryGetValue(folderName, out var folder)) {
					if (entryName.Length > indexOfSlash + 1) {  // 还有文件或文件夹，非空
						folder.hasItems = true;
					}
				} else {
					var fullPath = Path.Combine(zipPath, relativePath, folderName);
					var newFolder = new ZipFolderItem(entry, fullPath, zipPath) { hasItems = entryName.Length > indexOfSlash + 1 };
					folderMap[folderName] = newFolder;
					list.Add(newFolder);
				}
			} else {
				list.Add(new ZipFileItem(entry, zipPath));
			}
		}
		return list;
	}

	public void Dispose() {
		zipArchive.Dispose();
	}
}