using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ExplorerX.Utils;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 音乐 / 视频悬停预览弹窗的公共基类（v1.4.7 PF-040 去重）。
/// 负责：播放历史续播、媒体时钟生命周期（Load/Close）、时间与进度显示、滚轮定位。
/// 派生类只提供"如何挂/卸时钟与关闭媒体"（MediaPlayer 与 MediaElement 没有公共基类）
/// 以及差异化的 UI 更新（唱片旋转 / 封面）。
///
/// v1.4.7（PF-030）：CurrentTimeInvalidated 按帧触发 —— 时间文本改为整秒变化才赋值，
/// 并在未打开（IsOpen=false）或控制时钟无效时直接返回；进度条比例计算防时长 0 除零（Q-6）。
/// </summary>
public abstract class MediaPreviewPopupBase : PreviewPopup {
	/// <summary>播放历史（Uri → 上次播放位置）</summary>
	protected readonly Dictionary<Uri, TimeSpan> playHistory = new();

	protected MediaTimeline? timeline;
	protected ClockController? controller;

	/// <summary>v1.4.7（PF-030）：已显示的整秒数缓存（-1 = 尚未显示）</summary>
	private int lastCurrentSecond = -1;
	private int lastTotalSecond = -1;

	protected abstract string LogPrefix { get; }

	protected abstract TextBlock StatusText { get; }
	protected abstract TextBlock CurrentTimeText { get; }
	protected abstract TextBlock TotalTimeText { get; }
	protected abstract Slider ProgressSlider { get; }

	/// <summary>把时钟挂到派生类的媒体对象上（如 MediaPlayer.Clock = clock）</summary>
	protected abstract void AttachClock(MediaClock clock);

	/// <summary>把时钟置 null 并关闭底层媒体（释放文件句柄）</summary>
	protected abstract void DetachClockAndCloseMedia();

	/// <summary>创建新 timeline 之前的派生类钩子（如音乐：恢复唱片角度）</summary>
	protected virtual void OnBeforeCreateTimeline(Uri source) { }

	/// <summary>Load 成功（媒体时钟已挂上）后的派生类钩子（如音乐：设置默认封面并异步提取封面）</summary>
	protected virtual void OnAfterLoadStarted(string filePath) { }

	/// <summary>每帧进度更新时的派生类钩子（如音乐：更新唱片/唱针旋转角度）</summary>
	protected virtual void OnProgressUpdated(TimeSpan currentTime, double ratio) { }

	/// <summary>重置时间文本缓存（换文件/关闭后强制下一次回调重新写文本）</summary>
	protected void ResetClockDisplay() {
		lastCurrentSecond = -1;
		lastTotalSecond = -1;
	}

	private void Timeline_OnCurrentTimeInvalidated(object? sender, EventArgs e) {
		if (controller == null || !IsOpen) {
			return;  // v1.4.7（PF-030）：先判 IsOpen，关闭/未显示期间不再更新控件
		}
		var clock = controller.Clock;
		if (!clock.NaturalDuration.HasTimeSpan || !clock.CurrentTime.HasValue) {
			return;
		}
		var currentTime = clock.CurrentTime.Value;
		var naturalDuration = clock.NaturalDuration.TimeSpan;
		// v1.4.7（PF-030）：时间文本按整秒变化才赋值（原每帧 2 次 TimeSpan.ToString + 2 次 TextBlock.Text）
		var currentSecond = (int)currentTime.TotalSeconds;
		if (currentSecond != lastCurrentSecond) {
			lastCurrentSecond = currentSecond;
			CurrentTimeText.Text = currentTime.ToString(@"hh\:mm\:ss");
		}
		var totalSecond = (int)naturalDuration.TotalSeconds;
		if (totalSecond != lastTotalSecond) {
			lastTotalSecond = totalSecond;
			TotalTimeText.Text = naturalDuration.ToString(@"hh\:mm\:ss");
		}
		// Q-6：时长未知/为 0 时不做除法（原 currentTime / naturalDuration 会得到 NaN/∞）
		var ratio = naturalDuration > TimeSpan.Zero ? currentTime / naturalDuration : 0d;
		ProgressSlider.Value = ratio;
		OnProgressUpdated(currentTime, ratio);
	}

	/// <summary>派生类在媒体对象的 MediaOpened 事件中调用：按播放历史续播并显示文件名</summary>
	protected void HandleMediaOpened() {
		if (timeline == null || timeline.Source == null) {
			return;
		}
		if (playHistory.TryGetValue(timeline.Source, out var ts)) {
			controller?.Seek(ts, TimeSeekOrigin.BeginTime);
		}
		StatusText.Text = Path.GetFileName(FilePath);
	}

	public override void Load(string filePath) {
		if (!File.Exists(filePath)) {
			return;
		}
		// Load 由 100ms 悬停 timer 回调（FileListView.MouseHoverTimerWork）直接调用，外层无
		// try/catch；而媒体时钟创建/媒体释放等操作可能抛异常，App 的
		// DispatcherUnhandledException 又是 Handled = false → 异常会直接终止进程。
		// 照 ImagePreviewPopup 的既有模式做异常隔离：失败时复位并保持关闭。
		try {
			FilePath = filePath;
			StatusText.Text = "Loading".L();
			ResetClockDisplay();
			if (timeline != null && timeline.Source != null && controller != null) {
				if (playHistory.Count >= 200) { playHistory.Clear(); }  // 上限：长会话内存不累积
				playHistory[timeline.Source] = controller.Clock.CurrentTime.GetValueOrDefault();
				controller.Stop();
			}
			// 切换新文件前先释放旧媒体：连续悬停不同文件时，若只停时钟不关播放器，
			// WMP 会同时持有多个文件句柄（预览过的文件仍无法删除/重命名）。
			// 对未打开的媒体 Close 是安全空操作，故此处无条件调用。
			DetachClockAndCloseMedia();
			var newSource = new Uri(filePath, UriKind.Absolute);
			OnBeforeCreateTimeline(newSource);
			timeline = new MediaTimeline(newSource) {
				RepeatBehavior = RepeatBehavior.Forever
			};
			timeline.CurrentTimeInvalidated += Timeline_OnCurrentTimeInvalidated;
			var clock = timeline.CreateClock();
			AttachClock(clock);
			controller = clock.Controller;
			OnAfterLoadStarted(filePath);
			IsOpen = true;
		} catch (Exception ex) {
			App.Log("[Preview] " + LogPrefix + "预览加载失败: " + ex.Message);
			Close();  // 复位（含释放媒体句柄），保持关闭
		}
	}

	public override void Close() {
		IsOpen = false;
		if (timeline != null && timeline.Source != null && controller != null) {
			if (playHistory.Count >= 200) { playHistory.Clear(); }  // 上限：长会话内存不累积
			playHistory[timeline.Source] = controller.Clock.CurrentTime.GetValueOrDefault();
			controller.Stop();
		}
		DetachClockAndCloseMedia();
		FilePath = null;
		timeline = null;
		controller = null;
		ResetClockDisplay();
	}

	public override void HandleMouseScroll(MouseWheelEventArgs e) {
		if (controller != null && controller.Clock.NaturalDuration.HasTimeSpan) {
			var offset = controller.Clock.CurrentTime.GetValueOrDefault().Add(TimeSpan.FromMilliseconds(-e.Delta * 10));
			if (offset < TimeSpan.Zero) {
				offset = TimeSpan.Zero;
			} else if (offset > controller.Clock.NaturalDuration.TimeSpan) {
				offset = controller.Clock.NaturalDuration.TimeSpan;
			}
			controller?.Seek(offset, TimeSeekOrigin.BeginTime);
		}
	}
}
