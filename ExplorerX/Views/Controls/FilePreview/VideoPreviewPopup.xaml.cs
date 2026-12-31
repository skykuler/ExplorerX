using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 视频悬停预览弹窗。v1.4.7（PF-040）：公共部分（播放历史/时钟生命周期/进度显示/滚轮定位）
/// 已抽到 <see cref="MediaPreviewPopupBase"/>，本类只保留视频特有逻辑（MediaElement 挂钩）。
/// </summary>
public sealed partial class VideoPreviewPopup : MediaPreviewPopupBase {
	public static VideoPreviewPopup Instance { get; } = new();

	static VideoPreviewPopup() { }

	private VideoPreviewPopup() {
		InitializeComponent();
	}

	protected override string LogPrefix => "视频";

	protected override TextBlock StatusText => StatusTextBlock;
	protected override TextBlock CurrentTimeText => CurrentTimeTextBlock;
	protected override TextBlock TotalTimeText => TotalTimeTextBlock;
	protected override Slider ProgressSlider => TimeSlider;

	protected override void AttachClock(MediaClock clock) {
		// 注意不能调用 MediaElement.Stop()——本控件始终处于时钟模式（Clock 非 null），
		// 文档明确此时调用 Stop()/Play()/Pause() 会抛 InvalidOperationException；
		// 停播放由时钟控制器（controller.Stop()）负责。
		VideoPlayer.Clock = clock;
	}

	protected override void DetachClockAndCloseMedia() {
		// 原实现只操作 VideoPlayer.Clock 与 controller.Stop()，从不关闭底层媒体：
		// MediaElement 打开媒体期间持有文件句柄，而 Instance 是进程级单例、对象活到进程退出，
		// 导致预览过的视频文件在资源管理器里无法删除/重命名。
		// 这里先把 Clock 置 null 退出时钟模式（不可调用 Stop()：时钟模式下会抛
		// InvalidOperationException，见 AttachClock 中说明），再 Close() 关闭媒体、释放文件句柄；
		// 之后重新赋 Clock 会按文档自动打开新 Uri，Load 每次都会重建 timeline/Clock。
		VideoPlayer.Clock = null;
		VideoPlayer.Close();
	}

	private void VideoPlayer_OnMediaOpened(object? sender, RoutedEventArgs e) {
		HandleMediaOpened();
	}
}
