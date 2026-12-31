using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using ExplorerX.Models;
using ExplorerX.Win32;
using static ExplorerX.Win32.Win32Interop;

namespace ExplorerX.Views; 

/// <summary>
/// 显示一个托盘图标
/// </summary>
public partial class NotifyIconWindow {
	public NotifyIconWindow() {
		// 界面语言（zh-CN）已移至 App 启动时统一设置：
		// 本窗口在 MainWindow 之后创建，若在这里才设置，主窗口已用系统默认语言解析完资源，
		// 同一进程内会出现语言混用。见 App.RunStartupAsync 中的说明

		// B1 性能基线：托盘初始化在冷启动中耗时约 4.2 秒（v1.0.5~v1.0.7 三次实测），
		// 细分打点定位大头（InitializeComponent / NotifyIcon.Init / 剪贴板注册 / 剪贴板处理）
		var sw = System.Diagnostics.Stopwatch.StartNew();
		DataContext = this;
		var tData = sw.ElapsedMilliseconds;
		InitializeComponent();
		var tInit = sw.ElapsedMilliseconds;
		NotifyIcon.Init();
		var tNotify = sw.ElapsedMilliseconds;
		NotifyIcon.MouseDoubleClick += ShowWindow;
		NotifyIcon.WndProc += NotifyIcon_OnWndProc;

		// 注册剪贴板变化监听。
		// 原用 SetClipboardViewer（查看器链机制）——实测该方法注册时阻塞 4~12 秒
		// （向链上所有窗口同步发 WM_CHANGECBCHAIN，任一进程无响应即卡住），
		// 是"冷启动卡十几秒"的根因。改用 AddClipboardFormatListener（Vista+ 官方机制）：
		// 不注入链、无跨进程同步消息，注册毫秒级；剪贴板变化经 WM_CLIPBOARDUPDATE 通知。
		// 返回值表示注册成败——失败仅收不到剪贴板通知（粘贴按钮状态不自动刷新），不影响主功能，记日志即可
		var clipOk = AddClipboardFormatListener(NotifyIcon.Hwnd);
		var tClipViewer = sw.ElapsedMilliseconds;

		// 剪贴板内容初始化【移出启动链】（B1 后续修复）：
		// 读取剪贴板的耗时取决于系统剪贴板状态——被其它进程占用时（OpenClipboard 持续
		// 返回 ERROR_ACCESS_DENIED）会重试阻塞数秒（实测 2~13 秒），拖慢
		// "主窗口显示 → 列表可用"的关键路径。初始化只是为刷新粘贴按钮状态，
		// 延迟 1.5 秒执行完全无感；期间若发生剪贴板变化，WM_CLIPBOARDUPDATE 通知会照常刷新。
		var clipboardInitTimer = new System.Windows.Threading.DispatcherTimer {
			Interval = TimeSpan.FromSeconds(1.5)
		};
		clipboardInitTimer.Tick += (_, _) => {
			clipboardInitTimer.Stop();
			var clipSw = System.Diagnostics.Stopwatch.StartNew();
			DataObjectContent.HandleClipboardChanged();
			App.Log("[Tray] 延迟剪贴板初始化完成 耗时=" + clipSw.ElapsedMilliseconds + "ms（阻塞已移出启动链）");
		};
		clipboardInitTimer.Start();

		App.Log("[Tray] 初始化明细: DataContext=" + tData + "ms InitializeComponent=" + (tInit - tData)
			+ "ms NotifyIcon.Init=" + (tNotify - tInit) + "ms AddClipboardFormatListener=" + (tClipViewer - tNotify)
			+ "ms 成功=" + clipOk + " 合计=" + sw.ElapsedMilliseconds + "ms（剪贴板初始化已延迟）");
	}

	private void NotifyIcon_OnWndProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam) {
		switch ((WinMessage)msg) {
		case WinMessage.DeviceChange:
			if (lParam == IntPtr.Zero) {
				break;
			}
			var vol = Marshal.PtrToStructure<DevBroadcastVolume>(lParam);
			if (vol.deviceType == 0x2) {  // DBT_DEVTYPVOLUME
				var param = wParam.ToInt32();
				switch (param) {
				case 0x8000:  // DBT_DEVICEARRIVAL
				case 0x8004:  // DBT_DEVICEREMOVECOMPLETE
					// v1.2.9 B4B-30：拆分到达/移除语义——原实现合并同分支，让"插入设备"也把标签踢回主页。
					// 到达：原路径现在可用，重载原路径；移除：路径已失效，返回主页
					var isArrival = param == 0x8000;
					var driveLetter = DriveMaskToLetter(vol.unitMask);
					foreach (var mainWindow in MainWindow.AllWindows) {
						foreach (var fileTabControl in mainWindow.SplitGrid) {
							foreach (var tabItem in fileTabControl.TabItems) {
								switch (tabItem.PathType) {
								case PathType.Home:
									tabItem.Refresh();
									break;
								case PathType.LocalFolder:
								case PathType.Zip: {
									if (tabItem.FullPath[0] == driveLetter) {
										_ = isArrival
											? tabItem.LoadDirectoryAsync(tabItem.FullPath)  // 驱动器到达：重载原路径
											: tabItem.LoadDirectoryAsync(null);             // 驱动器移除：返回主页
									}
									break;
								}
								}
							}
						}
					}
					FolderOnlyItem.Home.UpdateDriveChildren();
					break;
				}
			}
			break;
		case WinMessage.ClipboardUpdate:
			// 剪贴板内容变化（AddClipboardFormatListener 注册后由系统发送，
			// 替代旧查看器链的 WM_DRAWCLIPBOARD/WM_CHANGECBCHAIN 转发逻辑）
			DataObjectContent.HandleClipboardChanged();
			break;
		case WinMessage.DwmColorizationColorChanged:
			// 用 WindowGlassColor 而非强转 WindowGlassBrush：
			// 高对比度/特殊主题下 WindowGlassBrush 可能不是 SolidColorBrush，强转会抛 InvalidCastException
			App.ChangeTheme(SystemParameters.WindowGlassColor);
			foreach (var mainWindow in MainWindow.AllWindows) {
				mainWindow.ApplyWindowTheme();   // v1.4.7（PF-008）：MainWindow.ChangeTheme 更名（全局资源已由 App.ChangeTheme 更新）
			}
			break;
		}
	}

	protected override void OnClosed(EventArgs e) {
		// 注销剪贴板监听（与构造中的 AddClipboardFormatListener 成对）
		RemoveClipboardFormatListener(NotifyIcon.Hwnd);
		// 退订托盘事件：NotifyIcon 持有的委托会强引用本窗口，
		// 若重建托盘窗口则旧窗口无法回收（成对管理生命周期）
		NotifyIcon.MouseDoubleClick -= ShowWindow;
		NotifyIcon.WndProc -= NotifyIcon_OnWndProc;
		// 释放托盘图标（从任务栏通知区移除）作为兜底：原先只依赖退出菜单 / App.OnExit 释放，
		// 窗口若经其它路径关闭（异常退出流程、后续新增的关闭入口），托盘图标会残留。
		// NotifyIcon.Dispose() 自身是幂等的（HandyControl 内部有 isDisposed 标志），
		// 因此与 App.OnExit、退出菜单的重复调用不会报错。
		NotifyIcon.Dispose();
		base.OnClosed(e);
	}

	private void ShowWindow(object sender, RoutedEventArgs e) {
		MainWindow.ShowWindow();
		NotifyIcon.CloseContextControl();
	}

	private void ExitButton_OnClick(object sender, RoutedEventArgs e) {
		NotifyIcon.Dispose();
		Application.Current.Shutdown();
	}
}