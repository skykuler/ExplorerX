using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using ExplorerX.Utils;

namespace ExplorerX.Views.Controls;

public sealed partial class TextPreviewPopup {
	public static TextPreviewPopup Instance { get; } = new();

	/// <summary>
	/// 文件名，ScrollViewer的Offset
	/// </summary>
	private readonly Dictionary<string, double> viewHistory = new();

	/// <summary>v1.4.7（PF-023）：加载代次号——Close/新 Load 递增，在途读取结果代次不符即丢弃</summary>
	private int loadGeneration;

	static TextPreviewPopup() { }

	private TextPreviewPopup() {
		InitializeComponent();
	}

	/// <summary>
	/// 文本预览用前景色（静态冻结：每次打开新建笔刷会产生不必要的对象与变更通知开销）
	/// v1.4.7（PF-044）：CreateFrozenBrush 已提取到 BrushHelper
	/// </summary>
	private static readonly SolidColorBrush LightTextBrush = BrushHelper.CreateFrozenBrush(Color.FromRgb(0xe6, 0xe6, 0xe6));

	public override async void Load(string filePath) {
		var generation = ++loadGeneration;
		if (!File.Exists(filePath)) {
			return;
		}
		// Load 由 100ms 悬停 timer 回调（FileListView.MouseHoverTimerWork）直接调用，外层无
		// try/catch：文件恰好被独占/删除/改名时 File.OpenRead、Read 会抛瞬态 IO 异常，
		// App 的 DispatcherUnhandledException 又是 Handled = false → 异常会直接终止进程。
		// 照 ImagePreviewPopup 的既有模式做异常隔离：失败时复位并保持关闭。
		try {
			if (FilePath != null) {
				AddHistory(FilePath);
			}
			FilePath = filePath;
			StatusTextBlock.Text = Path.GetFileName(filePath);
			// v1.4.7（PF-023）：读盘+检测+解码放后台线程；一次打开同时完成"是否文本"与"读取前段"
			// （FileUtils.TryReadTextFile 取代原"IsTextFile 一次打开 + 这里再开一次读内容"）
			var result = await Task.Run(() => {
				try {
					if (FileUtils.TryReadTextFile(filePath, out _, out var content)) {
						return (IsText: true, Content: content, Error: (string?)null);
					}
					return (IsText: false, Content: (string?)null, Error: (string?)null);
				} catch (Exception e) {
					return (IsText: false, Content: (string?)null, Error: e.Message);
				}
			});
			if (generation != loadGeneration) {
				return;  // 已被新的 Load / Close 取代
			}
			if (result.Error != null) {
				App.Log("[Preview] 文本预览加载失败: " + result.Error);
				Close();  // 复位并保持关闭
				return;
			}
			if (result.IsText) {
				TextBlock.Foreground = LightTextBrush;  // 复用冻结画刷
				TextBlock.Text = result.Content ?? string.Empty;
				if (viewHistory.TryGetValue(filePath, out var offsetY)) {
					ScrollViewer.ScrollToVerticalOffset(offsetY);
				} else {
					ScrollViewer.ScrollToHome();
				}
			} else {
				TextBlock.Foreground = Brushes.Yellow;
				TextBlock.Text = "#Unsupported_encoding".L();
			}
			IsOpen = true;
		} catch (Exception ex) {
			if (generation != loadGeneration) {
				return;
			}
			App.Log("[Preview] 文本预览加载失败: " + ex.Message);
			Close();  // 复位并保持关闭
		}
	}

	/// <summary>
	/// 记录某文件的滚动位置（含容量上限）。
	/// 原实现把「上限检查」写在 Load 的 `if (FilePath != null)` 分支里，而 Close 总在记录后
	/// 把 FilePath 置 null → “悬停打开→关闭”循环中只有 Close 在写字典（下次 Load 时
	/// FilePath 恒为 null，写入分支被跳过、上限检查同样被跳过），上限形同虚设，
	/// 字典会随浏览过的文件数无限增长（注释宣称的“长会话内存不累积”失效）。
	/// 统一收口到本方法后，Load 与 Close 两条写入路径都会先检查上限。
	/// </summary>
	private void AddHistory(string filePath) {
		if (viewHistory.Count >= 200) { viewHistory.Clear(); }  // 上限：长会话内存不累积
		viewHistory[filePath] = ScrollViewer.VerticalOffset;
	}

	public override void Close() {
		loadGeneration++;   // v1.4.7（PF-023）：作废在途异步读取
		IsOpen = false;
		TextBlock.Text = null;
		if (FilePath != null) {
			AddHistory(FilePath);
			FilePath = null;
		}
	}

	public override void HandleMouseScroll(MouseWheelEventArgs e) {
		ScrollViewer.ScrollToVerticalOffset(ScrollViewer.VerticalOffset - e.Delta);
	}
}