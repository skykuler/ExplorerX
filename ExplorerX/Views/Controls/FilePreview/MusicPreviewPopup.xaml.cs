using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ExplorerX.Utils;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 音乐悬停预览弹窗。v1.4.7（PF-040）：公共部分（播放历史/时钟生命周期/进度显示/滚轮定位）
/// 已抽到 <see cref="MediaPreviewPopupBase"/>，本类只保留音乐特有逻辑（MediaPlayer、唱片旋转、封面提取）。
/// </summary>
public sealed partial class MusicPreviewPopup : MediaPreviewPopupBase {
	public static MusicPreviewPopup Instance { get; } = new();

	// 原写法 `Path.GetExtension(FilePath)!.ToLower()` 用 `!` 掩盖了真实可空性：
	// FilePath 初始为 null（关闭后也会置 null），Path.GetExtension(null) 返回 null，
	// 随后的 ToLower() 会抛 NRE（属性一求值即崩）。改为模式匹配，null 时安全返回 false。
	// v1.2.9 V129-12：扩展名为文件名场景，大小写转换用文化无关版本（tr-TR 下 "I"→"ı" 会匹配失败）
	private bool HasCover => FilePath is { } p && Path.GetExtension(p)?.ToLowerInvariant() is ".mp3" or ".flac";

	public MediaPlayer MediaPlayer { get; } = new();

	private readonly DrawingImage musicImage;

	static MusicPreviewPopup() { }

	private MusicPreviewPopup() {
		musicImage = (DrawingImage)Application.Current.Resources["MusicDrawingImage"];
		InitializeComponent();
		MediaPlayer.MediaOpened += MediaPlayer_OnMediaOpened;
	}

	protected override string LogPrefix => "音乐";

	protected override TextBlock StatusText => StatusTextBlock;
	protected override TextBlock CurrentTimeText => CurrentTimeTextBlock;
	protected override TextBlock TotalTimeText => TotalTimeTextBlock;
	protected override Slider ProgressSlider => TimeSlider;

	protected override void AttachClock(MediaClock clock) {
		MediaPlayer.Clock = clock;
	}

	protected override void DetachClockAndCloseMedia() {
		// 原实现只调 controller.Stop()（仅停时钟），从不关闭底层 WMP 播放器：
		// MediaPlayer 打开媒体期间持有文件句柄，而 Instance 是进程级单例、对象活到进程退出，
		// 导致预览过的 mp3/flac 在资源管理器里无法删除/重命名。
		// 这里先断开时钟再 Close 播放器，关闭媒体、释放文件句柄；
		// Load 每次都会重建 timeline/Clock，Close 后再次赋 Clock 播放不受影响。
		MediaPlayer.Clock = null;
		MediaPlayer.Close();
	}

	protected override void OnBeforeCreateTimeline(Uri source) {
		if (playHistory.TryGetValue(source, out var ts)) {
			CoverImageRotation.Angle = ts.TotalSeconds * 18d;
		} else {
			CoverImageRotation.Angle = 0;
		}
	}

	protected override void OnAfterLoadStarted(string filePath) {
		// 先显示默认唱片图，真实封面由后台线程异步提取（见 LoadCoverAsync）：
		// 原实现同步调用 IconHelper.GetPathThumbnail，mp3/flac 会走 Shell COM 缩略图
		// 提取（同步 COM+IO），网络盘/慢盘/大封面时切歌明显卡顿、其它 UI 无响应。
		CoverImage.Source = musicImage;
		if (HasCover) {
			_ = LoadCoverAsync(filePath);   // v1.3.5：改为 async Task，用丢弃承接
		}
	}

	protected override void OnProgressUpdated(TimeSpan currentTime, double ratio) {
		CoverImageRotation.Angle = currentTime.TotalSeconds * 18d;
		DickHandleRotation.Angle = 3d + 8d * ratio;
	}

	private void MediaPlayer_OnMediaOpened(object? sender, EventArgs e) {
		HandleMediaOpened();
	}

	/// <summary>
	/// 后台线程提取音乐封面并回填。
	/// IconHelper.GetPathThumbnail 对 mp3/flac 走 Shell COM 缩略图提取（同步 IO），
	/// 放 UI 线程会卡顿；项目内列表图标已有后台提取的先例。
	/// IconHelper 内部经 HBitmap2BitmapSource / HIcon2BitmapSource 创建的位图均已 Freeze，
	/// 可安全跨线程交接（await 捕获 UI 同步上下文，赋值回到 UI 线程执行）。
	/// </summary>
	private async Task LoadCoverAsync(string filePath) {
		ImageSource? cover;
		try {
			cover = await Task.Run(() => IconHelper.GetPathThumbnail(filePath));
		} catch (Exception) {
			cover = null;  // 无内嵌封面/提取失败：保留默认唱片图
		}
		// 回填前校验 FilePath：快速切歌时旧任务可能晚于新任务完成，不校验会把旧文件的
		// 封面覆盖到新预览上；预览已关闭（IsOpen = false、FilePath = null）时也直接丢弃，
		// 避免已关闭的预览被"复活"或残留旧图。
		// v1.3.5（P2 修复）：原为 async void（非事件处理器，违反 async 规则），且回填赋值在
		// try 之外 —— 窗口关闭阶段 Dispatcher 已停时会抛 InvalidOperationException 逃逸成未处理异常。
		// 改为 async Task 并隔离回填赋值，调用点用 `_ =` 承接。
		try {
			if (cover != null && IsOpen && FilePath == filePath) {
				CoverImage.Source = cover;
			}
		} catch (Exception ex) {
			App.Log("[Preview] 音乐封面回填失败（忽略）: " + ex.Message);
		}
	}
}
