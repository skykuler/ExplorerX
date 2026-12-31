using System;
using System.Collections.Generic;
using ExplorerX.Models;

namespace ExplorerX.Utils;

/// <summary>
/// v1.2.19（M3）：ExplorerX 内"剪切"操作的路径记录（纯视觉状态，不读取系统剪贴板）。
///
/// 用途：列表项以半透明显示"已剪切待粘贴"状态（对齐 Windows 资源管理器视觉反馈），
/// 视觉由 FileListView.xaml 的 ListViewItem 容器样式（IsCut DataTrigger）实现。
///
/// 生命周期：
///   · 执行"剪切" → Set(选中项路径)；执行"复制"或粘贴完成 → Clear()；
///   · 目录加载完成（IsLoading→false）→ Apply(items) 校正显示——
///     切走再切回目录后，被剪切的条目仍保持半透明（列表重建时状态不丢）。
///
/// 边界说明：不监听外部程序的剪贴板变化（保持实现简单、零跨进程轮询开销）；
/// 本程序内的"复制"操作会清除该状态（用户语义已从"剪切"切换为"复制"）。
/// </summary>
internal static class CutStateTracker {
	/// <summary>当前"已剪切待粘贴"的完整路径集合（忽略大小写，与文件系统语义一致）</summary>
	private static readonly HashSet<string> Paths = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>记录一批新的剪切路径（先清空旧记录）</summary>
	public static void Set(IEnumerable<string> fullPaths) {
		Paths.Clear();
		foreach (var path in fullPaths) {
			Paths.Add(path);
		}
	}

	/// <summary>清空剪切记录</summary>
	public static void Clear() => Paths.Clear();

	/// <summary>
	/// 将剪切显示状态套用到一组列表项：命中记录 → IsCut=true；未命中 → IsCut=false。
	/// 未命中亦显式复位，使"列表重新加载"成为状态的自愈点（无需精确定位旧对象）。
	/// 开销：逐项一次哈希查询；IsCut 值不变时 setter 直接返回，不触发通知。
	/// </summary>
	public static void Apply(IEnumerable<FileListViewItem> items) {
		foreach (var item in items) {
			item.IsCut = Paths.Contains(item.FullPath);
		}
	}
}
