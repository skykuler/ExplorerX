using System.Windows.Media;

namespace ExplorerX.Utils;

/// <summary>
/// 画刷共享工具（v1.4.7 PF-044：合并 DiskDriveItem / TextPreviewPopup 两处 CreateFrozenBrush）。
/// </summary>
internal static class BrushHelper {
	/// <summary>创建冻结的纯色画刷：冻结后只共享一个实例，且可跨线程使用</summary>
	public static SolidColorBrush CreateFrozenBrush(Color color) {
		var brush = new SolidColorBrush(color);
		brush.Freeze();
		return brush;
	}
}
