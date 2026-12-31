using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using ExplorerX.Models;

namespace ExplorerX.Utils.Enumerators;

/// <summary>
/// 感谢微软大爹留接口，谢谢微软爹，谢谢微软爹
/// </summary>
internal class FileSystemItemEnumerator : IEnumerable<FileSystemItem> {
	private readonly string directory;
	private readonly FileListViewItem.LoadDetailsOptions loadOptions;

	public FileSystemItemEnumerator(string directory, in FileListViewItem.LoadDetailsOptions loadOptions) {
		this.directory = directory;
		this.loadOptions = loadOptions;
	}

	/// <summary>
	/// 每次枚举都创建独立的迭代器。
	/// 原实现"自身即迭代器"且返回 this：FileSystemEnumerator 是一次性的（枚举结束即释放目录句柄），
	/// 同一个实例第二次枚举会失败或直接返回空；拆分后调用方可重复枚举，
	/// 且每个迭代器各自持有并释放自己的目录句柄
	/// </summary>
	public IEnumerator<FileSystemItem> GetEnumerator() => new Impl(directory, loadOptions);

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	private sealed class Impl : FileSystemEnumerator<FileSystemItem> {
		private readonly FileListViewItem.LoadDetailsOptions loadOptions;

		public Impl(string directory, in FileListViewItem.LoadDetailsOptions loadOptions) : base(directory, EnumerationOptionsFactory.Create()) {
			this.loadOptions = loadOptions;
		}

		protected override FileSystemItem TransformEntry(ref FileSystemEntry entry) {
			FileSystemItem item;
			if (entry.IsDirectory) {
				item = new FolderItem(new DirectoryInfo(entry.ToFullPath()), loadOptions);  // TODO：或许可以直接用entry？
			} else {
				item = new FileItem(new FileInfo(entry.ToFullPath()), loadOptions);
			}
			// 时间戳在枚举时已由系统一并返回，预填零额外 IO。
			// 不预填的话，按修改时间排序时全部条目先以哨兵值(DateTime.MaxValue)排在末尾，
			// 懒加载后再逐个跳到正确位置，大目录下表现为列表持续抖动。
			// 1601-01-01 是 Win32 文件时间的"无值"表示（部分文件系统不支持），需排除
			PresetIfValid(item, entry.LastWriteTimeUtc, entry.CreationTimeUtc);
			return item;
		}

		private static void PresetIfValid(FileSystemItem item, DateTimeOffset lastWrite, DateTimeOffset creation) {
			var modified = lastWrite.Year > 1601 ? lastWrite.LocalDateTime : default;
			var created = creation.Year > 1601 ? creation.LocalDateTime : default;
			if (modified != default || created != default) {
				item.PresetTimestamps(modified, created);
			}
		}
	}
}
