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
internal class FolderOnlyItemEnumerator : IEnumerable<FolderOnlyItem> {
	private readonly string directory;
	private readonly FolderOnlyItem parent;

	public FolderOnlyItemEnumerator(string directory, in FolderOnlyItem parent) {
		this.directory = directory;
		this.parent = parent;
	}

	/// <summary>
	/// 每次枚举都创建独立的迭代器。
	/// 原实现"自身即迭代器"且返回 this：FileSystemEnumerator 是一次性的（枚举结束即释放目录句柄），
	/// 同一个实例第二次枚举会失败或直接返回空；拆分后调用方可重复枚举。
	/// 目录句柄由各迭代器（<see cref="Impl"/>，继承自 FileSystemEnumerator）在其 Dispose 中释放，
	/// 本类不持有任何句柄，故无需实现 IDisposable
	/// </summary>
	public IEnumerator<FolderOnlyItem> GetEnumerator() => new Impl(directory, parent);

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	private sealed class Impl : FileSystemEnumerator<FolderOnlyItem> {
		private readonly FolderOnlyItem parent;

		public Impl(string directory, in FolderOnlyItem parent) : base(directory, EnumerationOptionsFactory.Create()) {
			this.parent = parent;
		}

		protected override bool ShouldIncludeEntry(ref FileSystemEntry entry) {
			if (entry.IsDirectory) {
				return true;
			}
			// v1.2.9：B4A-25 —— 后缀比较忽略大小写：".ZIP" 压缩包原被漏过，侧边栏看不到
			if (entry.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) {
				return true;
			}
			return false;
		}

		protected override FolderOnlyItem TransformEntry(ref FileSystemEntry entry) {
			if (entry.IsDirectory) {
				return new FolderOnlyItem(new DirectoryInfo(entry.ToFullPath()), parent);  // TODO：或许可以直接用entry？
			}
			return new FolderOnlyItem(entry.ToFullPath(), string.Empty, parent);
		}
	}
}
