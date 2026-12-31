using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ExplorerX.Command;
using ExplorerX.Converter;
using ExplorerX.Database;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Models;
using ExplorerX.Services;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using ExplorerX.ViewModels;
using ExplorerX.Views.Controls;
using ExplorerX.Win32;
using HandyControl.Tools;
using HandyControl.Tools.Interop;
using static ExplorerX.Shell32.Shell32Interop;
using static ExplorerX.Win32.Win32Interop;
using Hc = HandyControl.Controls;
using TextBox = HandyControl.Controls.TextBox;

namespace ExplorerX.Views;

public sealed partial class MainWindow {
	/// <summary>
	/// 获取聚焦的窗口，可能为null
	/// </summary>
	public static MainWindow? FocusedWindow => All.Count > 0 ? All.FirstOrDefault(static mw => mw.IsFocused) ?? All[0] : null;


	public static IReadOnlyList<MainWindow> AllWindows => All;

	/// <summary>
	/// 所有打开的窗口
	/// </summary>
	private static readonly List<MainWindow> All = new();

	/// <summary>
	/// 窗口打开时，每 150ms 触发一次。
	/// 原为 100ms：心跳用于"按住 Space 悬停预览"等场景，150ms 的响应差异无感，
	/// 但可减少约 1/3 的定时器唤醒次数（含 Keyboard 状态查询），降低常态 CPU 占用。
	/// </summary>
	public static event Action? FrequentTimerElapsed;

	private static readonly DispatcherTimer FrequentTimer = new(TimeSpan.FromMilliseconds(150), DispatcherPriority.Input, static (_, _) => {
		// 逐个调用订阅者并隔离异常：这是每 100ms 触发的心跳定时器，
		// 任一订阅者抛出异常都不应导致整个应用崩溃（也会阻止后续订阅者执行）
		var handlers = FrequentTimerElapsed;
		if (handlers == null) {
			return;
		}
		foreach (var handler in handlers.GetInvocationList()) {
			try {
				((Action)handler)();
			} catch (Exception ex) {
				App.Log("FrequentTimer subscriber failed: " + ex.Message);
			}
		}
	}, Application.Current.Dispatcher);

	/// <summary>
	/// 固定标签休眠检查定时器（每 30 秒扫描一次）。
	/// 固定标签长时间未被查看时释放其内存与文件监控，重新激活时自动重新加载（与主流浏览器的标签休眠一致）。
	/// </summary>
	private static readonly DispatcherTimer SleepCheckTimer = new(TimeSpan.FromSeconds(30), DispatcherPriority.Background, static (_, _) => CheckSleepingTabs(), Application.Current.Dispatcher);

	private static void CheckSleepingTabs() {
		try {
			if (!Settings.Current[Settings.CommonSettings.AutoSleepPinnedTabs].AsBoolean(true)) {
				return;
			}
			var minutes = Settings.Current[Settings.CommonSettings.SleepAfterMinutes].AsInt32(10);
			if (minutes < 1) {
				minutes = 10;
			}
			var now = DateTime.Now;
			foreach (var window in All) {
				foreach (var tabControl in window.SplitGrid) {
					var selected = tabControl.SelectedItem;
					foreach (var item in tabControl.Items) {
						if (item is FileTabViewModel { IsPinned: true, IsSleeping: false, IsLoading: false } vm
							&& !ReferenceEquals(vm, selected)
							&& (now - vm.LastActiveTime).TotalMinutes >= minutes) {
							vm.Sleep();
						}
					}
				}
			}
		} catch (Exception e) {
			App.Log("[Sleep] 检查失败: " + e.Message);
		}
	}

	public SimpleCommand SideBarItemPreviewMouseUpCommand { get; }
	public SimpleCommand SideBarItemClickCommand { get; }
	public FileItemCommand SideBarPcItemCommand { get; }
	public SplitGrid SplitGrid { get; }
	public HwndSource Hwnd { get; }

	/// <summary>
	/// 由于侧边栏ThisPC不可选中，所以右键按下时用这个代表选中的Item
	/// </summary>
	private FolderOnlyItem? selectedSideBarPcItem;
	/// <summary>
	/// 侧边栏“此电脑”项目的右键菜单
	/// </summary>
	private readonly ContextMenu sideBarPcItemContextMenu;

	private readonly ILoggerService logger;
	private readonly IConfigureService configure;

	public MainWindow(string? startupPath, bool startUpLoad = true) {
		// B3 诊断：构造分段打点（定位"主窗口构造期间 UI 被占"的具体段）
		App.Log("[MW] 构造开始");
		logger = Service.Resolve<ILoggerService>();
		configure = Service.Resolve<IConfigureService>();

		// B3 诊断：首帧渲染完成时刻（WPF 保证的"第一帧已呈现"事件）。
		// 与 [Startup] 主窗口显示打点对比，可判断"窗口出现后到首帧渲染"是否耗时异常
		// v1.1.9 置前修复：首次渲染完成后自动置前——覆盖"被其它进程（命令行/第三方工具）
		// 启动"场景：前台锁定会拒绝被启动进程的自我置前，BringToFront 内含 AttachThreadInput
		// 强制路径（ForceForegroundWindow），确保窗口出现在最前
		var firstRenderHandled = false;
		ContentRendered += (_, _) => {
			App.Log("[MW] ContentRendered（首帧渲染完成）");
			if (!firstRenderHandled) {
				firstRenderHandled = true;
				BringToFront();
			}
		};

		// B2-06: All.Add(this) moved to the END of the constructor - a half-initialized window must
		// not enter the static All list (it would become a zombie target for FocusedWindow/OpenPath/
		// ShowWindow/the 30s sleep-check timer if construction throws midway)

		var screenWidth = SystemParameters.PrimaryScreenWidth;
		var screenHeight = SystemParameters.PrimaryScreenHeight;
		Width = Math.Min(configure.LoadInt("WindowWidth", 1200), screenWidth);
		// 高度同样按屏幕裁剪：低分辨率/小屏下原先可能超出屏幕底部（宽度已裁剪但高度漏了）
		Height = Math.Min(configure.LoadInt("WindowHeight", 800), screenHeight);

		var left = configure.LoadInt("WindowLeft");
		var top = configure.LoadInt("WindowTop");
		var isInvalidPos = false;
		if (left < 300 - Width || left > screenWidth - 100) {
			left = (int)(screenWidth - Width) / 2;
			isInvalidPos = true;
		}
		if (top < 0 || top > screenHeight - 100) {  // 原误用 left：Top 越界检测失效，窗口可能出现在屏幕外
			top = (int)(screenHeight - Height) / 2;
			isInvalidPos = true;
		}
		if (All.Count > 0 || isInvalidPos) {  // B2-06: this window is not in All yet (added at ctor end) - "> 0" equals the old "other windows exist"
			var rand = new Random((int)DateTime.Now.Ticks);
			left += rand.Next(-100, 100);
			top += rand.Next(-100, 100);
		}
		Left = Math.Min(Math.Max(300 - Width, left), screenWidth - 100);
		Top = Math.Min(Math.Max(0, top), screenHeight - 100);

		DataContext = this;
		InitializeComponent();
		// v0.1（Win11 字体栈）：窗口级字体（Control.FontFamily 可继承，子元素全部跟随）；
		// 菜单/工具提示不参与窗口继承，由 App.xaml 的隐式样式补齐
		FontFamily = App.UiFontFamily;
		App.Log("[MW] InitializeComponent 完成");
		// v1.3.4（B 阶段启动优化）：细粒度打点 —— 构造期 320ms 未定位（构造函数总耗时约 590ms，
		// 已知 EnsureHandle 94 + SplitGrid 9 + ChangeTheme 1，其余来源不明），先量再优化
		var tCtorInit = Environment.TickCount64;

		// 标题中的版本号动态取自程序集（唯一来源是 csproj），避免 XAML 硬编码随版本升级漂移；
		// 多开实例额外加标识，便于同时运行不同版本时区分窗口
		var asmVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
		Title = "ExplorerX v" + (asmVersion != null ? asmVersion.ToString(3) : "?");
		if (App.IsSecondaryInstance) {
			Title += "（多开实例）";
		}

		sideBarPcItemContextMenu = (ContextMenu)Resources["SideBarPcItemContextMenu"];
		sideBarPcItemContextMenu.DataContext = this;

		SideBarItemPreviewMouseUpCommand = new SimpleCommand(SideBarItem_OnPreviewMouseUp);
		SideBarItemClickCommand = new SimpleCommand(SideBarItem_OnClick);

		SideBarPcItemCommand = new FolderOnlyItemCommand {
			SelectedItemsProvider = () => selectedSideBarPcItem != null ? new[] { selectedSideBarPcItem } : Array.Empty<FileListViewItem>(),
			// v1.4.7（PF-004）：改统一解析入口（焦点窗格优先）——原 MouseOverTabControl（最后悬停窗格）
			// 在分屏下会让侧边栏右键 OpenInNewTab/Paste/Delete 作用到错误窗格
			TabControlProvider = static () => FileTabControl.ResolveCurrentTabControl()
		};

		// v1.2.12：重命名弹窗已移除（改为列表内联编辑，见 FileNameCell 与
		// FileTabViewModel.BeginRename / CommitRename / CancelRename）

		if (configure.LoadBoolean("WindowMaximized")) {
			WindowState = WindowState.Maximized;
			IsMaximized = true;
		}

		FrequentTimer.Start();
		// 固定标签休眠检查：原实现只创建了 SleepCheckTimer 却从未 Start，
		// 导致 CheckSleepingTabs 永不执行 —— 设置里的"固定标签自动休眠"
		// （AutoSleepPinnedTabs / SleepAfterMinutes）是彻底的死功能，用户开启后毫无效果。
		// 与 FrequentTimer 一样按窗口数管理：首个窗口启动，最后一个窗口关闭时停止
		SleepCheckTimer.Start();
		App.Log("[MW-Ctor] 命令/资源/定时器 +" + (Environment.TickCount64 - tCtorInit) + "ms");

		var tCtorEnsure = Environment.TickCount64;
		Hwnd = HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle())!;
		Hwnd.AddHook(WndProc);
		App.Log("[MW-Ctor] EnsureHandle +" + (Environment.TickCount64 - tCtorEnsure) + "ms");

		// 取消控制按钮
		SetWindowLong(Hwnd.Handle, GWL_STYLE, GetWindowLong(Hwnd.Handle, GWL_STYLE) & ~WS_SYSMENU);

		var tCtorSplit = Environment.TickCount64;
		SplitGrid = new SplitGrid(this, null);
		ContentGrid.Children.Add(SplitGrid);
		App.Log("[MW-Ctor] SplitGrid +" + (Environment.TickCount64 - tCtorSplit) + "ms");

		// 主题（v1.4.7 PF-008：全局资源由 App 的统一订阅者更新一次；这里只应用本窗口的 DWM/材质设置，
		// 不再订阅 Settings.ThemeChanged（改由 App.ApplyThemeToAllWindows 遍历窗口调用本方法））
		var tCtorTheme = Environment.TickCount64;
		ApplyWindowTheme();
		App.Log("[MW-Ctor] ChangeTheme +" + (Environment.TickCount64 - tCtorTheme) + "ms");

		var tCtorStartupLoad = Environment.TickCount64;
		if (startUpLoad) {
			// v1.3.6：**回滚 v1.3.4 的"延迟到 ContentRendered"优化**。
			// 用户实机反馈：打开后完全空白（无标签页、无文件列表），说明 ContentRendered 的触发
			// 在真实使用环境不可靠 —— 窗口被遮挡/最小化启动/首次渲染被跳过时可能不触发，
			// 一旦不触发，延迟注册的加载就**永远不会执行**，首屏彻底空白。
			// 启动耗时（~1.8s）换"必定加载"的确定性，值得。
			// 若后续还要优化启动，必须用**确定性兜底**（如 Loaded + 超时定时器双保险），
			// 不能只依赖单个渲染事件。
			try {
				if (startupPath == null) {
					_ = SplitGrid.FileTabControl.StartUpLoad(App.Args.Paths.ToArray());
				} else {
					_ = SplitGrid.FileTabControl.StartUpLoad(startupPath);
				}
			} catch (Exception e) {
				App.Fatal(e);
			}
		}
		App.Log("[MW-Ctor] StartUpLoad 发起 +" + (Environment.TickCount64 - tCtorStartupLoad) + "ms（构造期，v1.3.6 已回滚延迟加载）");
		// v1.2.8：侧边栏状态恢复从"首次 SelectionChanged"（隐式时机，依赖 TabControl
		// auto-select 的行为细节）改为窗口 Loaded 显式执行（OnWindowLoaded）：
		// 消除对首次事件时机的隐式依赖，恢复时序明确可控。
		// 选自 Loaded 的依据（实测时序：Show → auto-select 事件 → Loaded → ContentRendered）：
		// ① 晚于 auto-select（恢复结果不会被其覆盖）；② 早于首帧渲染（恢复对用户不可见，无闪动）；
		// ③ 首次布局已完成，窗口实际宽度可用于宽度恢复
		Loaded += OnWindowLoaded;

		// B2-06: add to the static list only now that construction has succeeded (see the removal
		// note near the top of the constructor)
		All.Add(this);
		App.Log("[MW] 构造完成");
	}

	private WindowBackdrop windowBackdrop;

	/// <summary>
	/// v1.4.7（PF-008）：只应用"本窗口"的窗口材质（DWM/亚克力/云母/阴影/圆角）。
	/// 全局主题资源（Application.Resources）改由 App 的统一订阅者（ApplyThemeToAllWindows）更新一次——
	/// 原实现把 App.ChangeTheme 放在这里（每窗口实例处理器）→ N 窗 = N 次全局资源字典加载 +
	/// 启动期重复 2 次（App 统一调用 + 主窗口构造调用）
	/// </summary>
	public void ApplyWindowTheme() {
		var hwnd = Hwnd.Handle;
		var isWin11 = Environment.OSVersion.Version >= Version.Parse("10.0.22000.0");
		var windowBackdrop = Settings.Current.WindowBackdrop;
		var isDarkMode = Settings.Current.IsDarkMode;

		switch (this.windowBackdrop) {
		case WindowBackdrop.Acrylic:
			InteropMethods.DisableAcrylic(hwnd);
			break;
		case WindowBackdrop.Mica:
			if (isWin11) {
				var falseValue = 0;
				DwmSetWindowAttribute(Hwnd.Handle, DwmWindowAttribute.MicaEffect, ref falseValue, sizeof(uint));
			}
			break;
		}

		switch (windowBackdrop) {
		case WindowBackdrop.Acrylic:
			// 亚克力底色：用户选了配色时用该色调染色（否则按深/浅色用纯黑/纯白）。
			// 不这样做的话，窗口底色固定为黑白，无论选什么配色背景都显得是"黑色主题"
			uint? acrylicTint = null;
			if (Settings.Current.SelectedAccentColor is { } accent) {
				var (tR, tG, tB) = App.GetAccentTintColor(accent, isDarkMode, 0.22);
				acrylicTint = (uint)(tR << 16 | tG << 8 | tB);
			}
			InteropMethods.EnableAcrylic(hwnd, isDarkMode, 100U, acrylicTint);
			InteropMethods.EnableShadows(hwnd);
			break;
		case WindowBackdrop.Mica:
			if (isWin11) {
				var trueValue = 1;
				DwmSetWindowAttribute(Hwnd.Handle, DwmWindowAttribute.MicaEffect, ref trueValue, sizeof(uint));
			}
			break;
		}

		// v0.1（Win11 窗口装饰）：窗圆角（DWMWA_WINDOW_CORNER_PREFERENCE=33 → DWMWCP_ROUND=2）与
		// 暗色标题栏（DWMWA_USE_IMMERSIVE_DARK_MODE=20）改为对所有背板模式统一设置——
		// 原实现只在亚克力模式设圆角、只在云母模式设暗色标题栏，纯色模式下两者皆无。
		// Win11 build 22000+ 生效；更早系统调用失败（返回非 0），静默忽略。
		if (isWin11) {
			InteropMethods.EnableRoundCorner(hwnd);
			var isDarkTitleBar = isDarkMode ? 1 : 0;
			DwmSetWindowAttribute(Hwnd.Handle, DwmWindowAttribute.UseImmersiveDarkMode, ref isDarkTitleBar, sizeof(uint));
		}

		this.windowBackdrop = windowBackdrop;
	}

	private static long lastMsgExitTick;
	private static int lastMsgId;

	private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) {
		// 消息间隙 + 处理耗时检测（v1.1.8 起，v1.2.1 保留）：定位"UI 线程被长时间占用"的归属——
		// 间隙大 → 占用发生在两条消息之间（Dispatcher/渲染内部）；处理耗时长 → 占用就在这条消息的处理逻辑里。
		// 仅异常时输出日志（gap>500ms / 耗时>300ms），每消息成本仅为两次时间戳读取（纳秒级），
		// 是排查用户端偶发卡顿的关键现场证据（今日曾靠它定位 0xC0AD 消息）
		var enterTick = System.Diagnostics.Stopwatch.GetTimestamp();
		var gapMs = lastMsgExitTick == 0 ? 0
			: (enterTick - lastMsgExitTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
		if (gapMs > 500) {
			App.Log("[WndProc] 消息间隙 " + gapMs.ToString("F0") + "ms（上条=0x"
				+ lastMsgId.ToString("X") + " 本条=0x" + msg.ToString("X") + "）");
		}
		try {
		switch ((WinMessage)msg) {
		case WinMessage.NcHitTest:
			if (!TryGetPointFromLParam(lParam, out var hitPoint)) {
				// v1.4.7（F-016）：解析失败只放行（交回默认处理），不再置 handled=true 返回 0（HTNOWHERE）
				break;
			}
			if (IsPointInElement(hitPoint, MaximizeToggleButton)) {
				handled = true;
				MaximizeToggleButton.IsMouseOver = true;
				return new IntPtr(9);  // HTMAXBUTTON，支持 Win11 SnapLayout
			}
			MaximizeToggleButton.IsMouseOver = false;
			if (IsPointInElement(hitPoint, MinimizeWindowButton)) {
				handled = true;
				return new IntPtr(1);  // HTCLIENT，让最小化按钮正常接收点击
			}
			break;
		case WinMessage.NcLButtonDown:
			if (!TryGetPointFromLParam(lParam, out var downPoint)) {
				// v1.4.7（F-016）：解析失败只放行（交回默认处理），不返回 0
				break;
			}
			if (IsPointInElement(downPoint, MaximizeToggleButton)) {
				handled = true;
				MaximizeToggleButton.IsMouseLeftButtonDown = true;
			}
			break;
		case WinMessage.NcMouseLeave:
			MaximizeToggleButton.IsMouseOver = false;
			break;
		case WinMessage.NcLButtonUp:
			if (MaximizeToggleButton.IsMouseLeftButtonDown) {
				MaximizeToggleButton.IsMouseLeftButtonDown = false;
				if (!TryGetPointFromLParam(lParam, out var upPoint)) {
					// v1.4.7（F-016）：解析失败只放行（交回默认处理），不返回 0
					break;
				}
				if (IsPointInElement(upPoint, MaximizeToggleButton)) {
					handled = true;
					WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
				}
			}
			break;
		}
		return IntPtr.Zero;
		} finally {
			var costMs = (System.Diagnostics.Stopwatch.GetTimestamp() - enterTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			if (costMs > 300) {
				App.Log("[WndProc] 消息 0x" + msg.ToString("X") + " 处理耗时 " + costMs.ToString("F0") + "ms");
			}
			lastMsgExitTick = System.Diagnostics.Stopwatch.GetTimestamp();
			lastMsgId = msg;
		}
	}

	/// <summary>
	/// 解析 WM_NCHITTEST 等消息的 lParam 为屏幕坐标（低16位有符号 x，高16位有符号 y）。
	/// v1.4.7（F-016）：改用位运算（ToInt64 + 取低 32 位的两个 short），不经异常——
	/// 原实现 lParam.ToInt32() 在副屏位于主屏上方（y<0）时低 32 位 bit31=1 → 抛 OverflowException
	/// → 返回 false → WndProc 返回 HTNOWHERE → 该屏上窗口命中测试全失效（点击穿透/拖不动标题栏）。
	/// 位运算对任意 lParam 均合法，恒返回 true（不存在"非法才失败"的路径）；
	/// 保留 out 签名与调用点结构，调用侧失败分支已改为放行（不再置 handled=true 返回 0/HTNOWHERE）。
	/// </summary>
	private static bool TryGetPointFromLParam(IntPtr lParam, out Point point) {
		var l = lParam.ToInt64();
		point = new Point((short)(l & 0xffff), (short)((l >> 16) & 0xffff));
		return true;
	}

	private static bool IsPointInElement(Point point, FrameworkElement element) {
		var rect = new Rect(element.PointToScreen(new Point()), new Size(element.Width, element.Height));
		return rect.Contains(point);
	}

	/// <summary>
	/// 打开给定的路径，如果没有窗口就打开一个新的，如果有窗口就会在FocusedTabControl打开新标签页，需要在UI线程调用
	/// </summary>
	/// <param name="path"></param>
	public static async Task OpenPath(string? path) {
		if (All.Count == 0) {  // 窗口都关闭了
			new MainWindow(path).Show();
		} else {
			var tabControl = FileTabControl.FocusedTabControl!;
			tabControl.MainWindow.BringToFront();
			await tabControl.OpenPathInNewTabAsync(path);
		}
	}

	/// <summary>
	/// 显示主窗口
	/// </summary>
	public static void ShowWindow() {
		if (All.Count == 0) {  // 窗口都关闭了
			new MainWindow(null).Show();
		} else {
			foreach (var mainWindow in All) {
				mainWindow.BringToFront();
			}
		}
	}

	/// <summary>
	/// 显示窗口，置顶并Focus，需要在UI线程调用
	/// </summary>
	/// <remarks>
	/// 原实现只调用了 WPF 的 <c>Focus()</c>（设置窗口内的键盘焦点），**不会**把窗口提到前台——
	/// 于是"被其它进程启动后窗口被其它程序遮挡"的问题一直存在。
	/// 现按强度递进依次尝试：
	///   ① 还原最小化状态（ShowWindow SW_RESTORE，比只改 WindowState 更可靠）；
	///   ② Topmost 翻转（仅提升 Z 序，作为兜底）；
	///   ③ Window.Activate()（内部调用 SetForegroundWindow）；
	///   ④ 显式 SetForegroundWindow —— 跨进程启动时前台锁定可能让 ③ 只闪烁任务栏，
	///      显式再调一次可提高成功率（若仍被系统拒绝，任务栏会闪烁提示用户，属可接受降级）；
	///   ⑤ 【v1.1.9 新增】AttachThreadInput 技巧 —— 当前台锁定仍拒绝 ④ 时，临时把本线程
	///      输入队列附加到当前前台线程，使 SetForegroundWindow 被视为前台线程调用而成功。
	///      这是不依赖外部放行的用户态标准解法，覆盖"从任意场景唤起窗口"。
	/// </remarks>
	public void BringToFront() {
		if (Visibility != Visibility.Visible) {
			Visibility = Visibility.Visible;
		}
		var handle = new WindowInteropHelper(this).Handle;
		if (WindowState == WindowState.Minimized) {
			WindowState = WindowState.Normal;
		}
		if (handle != IntPtr.Zero) {
			Win32Interop.ShowWindow(handle, Win32Interop.SW_RESTORE);
		}
		var topmost = Topmost;
		Topmost = false;
		Topmost = true;
		Topmost = topmost;
		Activate();
		if (handle != IntPtr.Zero) {
			// v1.1.9：置前链路可观测（失败时无声无息，日志用于用户实测反馈定位）
			var foregroundBefore = Win32Interop.GetForegroundWindow();
			if (!Win32Interop.SetForegroundWindow(handle)) {
				// ④ 被前台锁定拒绝：用 AttachThreadInput 技巧强制成功（v1.1.9）
				App.Log("[ToFront] SetForegroundWindow 被拒（前台=0x" + foregroundBefore.ToString("X")
					+ "），启用 AttachThreadInput 强制置前");
				ForceForegroundWindow(handle);
			} else {
				App.Log("[ToFront] SetForegroundWindow 成功（前台=0x" + foregroundBefore.ToString("X") + "）");
			}
		}
		Focus();
	}

	/// <summary>
	/// 强制把窗口带到前台（v1.1.9）：临时把本线程输入队列附加到当前前台线程，
	/// 绕过"前台锁定"限制。失败时静默降级（调用方已有 Topmost 兜底）。
	/// </summary>
	private static void ForceForegroundWindow(IntPtr handle) {
		try {
			var foreground = Win32Interop.GetForegroundWindow();
			var currentThread = Win32Interop.GetCurrentThreadId();
			if (foreground != IntPtr.Zero && foreground != handle) {
				var foregroundThread = Win32Interop.GetWindowThreadProcessId(foreground, IntPtr.Zero);
				if (foregroundThread != 0 && foregroundThread != currentThread &&
				    Win32Interop.AttachThreadInput(currentThread, foregroundThread, true)) {
					try {
						var ok = Win32Interop.SetForegroundWindow(handle);
						Win32Interop.SetFocus(handle);
						App.Log("[ToFront] AttachThreadInput 强制置前：" + (ok ? "成功" : "仍被拒"));
					} finally {
						Win32Interop.AttachThreadInput(currentThread, foregroundThread, false);
					}
					return;
				}
				App.Log("[ToFront] AttachThreadInput 附加失败（前台线程=" + foregroundThread + " 本线程=" + currentThread + "）");
			}
			// 无前台窗口可附加（极端情况）：直接再试一次
			var ok2 = Win32Interop.SetForegroundWindow(handle);
			App.Log("[ToFront] 无前台窗口可附加，直接重试：" + (ok2 ? "成功" : "失败（窗口已在 Z 顶，用户可见）"));
		} catch (Exception e) {
			App.Log("[ToFront] 置前异常（非致命）: " + e.Message);
		}
	}

	// v1.2.12：重命名弹窗（renameContentDialog / renameTextBox / StartRename）已整体移除——
	// 重命名改为列表内联编辑（Windows 内置风格，见 Views/Controls/FileNameCell 与
	// FileTabViewModel.BeginRename / CommitRename / CancelRename）

	#region 侧边栏

	/// <summary>
	/// 侧边栏导航去重：记录上次导航的路径与时间（仅 UI 线程访问，无需同步）。
	/// v1.4.7（F-025）：由 static 改为实例字段（按窗口隔离）——原静态字段跨窗口共享 500ms 去重窗，
	/// A 窗点侧栏后 500ms 内 B 窗点同一文件夹会被吞（"点了没反应"）
	/// </summary>
	private string? lastSideBarNavPath;
	private DateTime lastSideBarNavTime;

	private void SideBarItem_OnPreviewMouseUp(object? args) {
		var e = (MouseButtonEventArgs)args!;
		if (e.ChangedButton == MouseButton.Right && e.OriginalSource is FrameworkElement frameworkElement) {
			if (frameworkElement.DataContext is FolderOnlyItem folderOnlyItem) {
				selectedSideBarPcItem = folderOnlyItem;
				sideBarPcItemContextMenu.SetValue(FileItemAttach.FileItemProperty, folderOnlyItem);
				sideBarPcItemContextMenu.IsOpen = true;
			}
			e.Handled = true;
		}
	}

	/// <summary>
	/// 侧边栏项点击。
	/// 本方法是【静态 async void】，异常无法被捕获：直接抛到 DispatcherUnhandledException，
	/// 而 App 对该事件设 Handled=false → 进程立即终止（无提示）。
	/// 这里有三重风险叠加，必须整体保护：
	///   ① args 为 null 时 (RoutedEventArgs)args! 抛 NRE
	///   ② 无焦点标签页时 FocusedTabControl! / SelectedTab 为 null 抛 NRE
	///   ③ LoadDirectoryAsync 失败（路径不可访问）抛异常
	/// 另外：XAML 里 Click 与 MouseDoubleClick 绑定了同一个命令，
	/// 双击会触发 2 次 Click + 1 次 MouseDoubleClick。原实现只在双击分支判事件类型，
	/// 导致双击文件夹时"打开目录"被执行两次（第二次会取消第一次的加载），
	/// 故此处用事件类型区分：仅单击 Click（非 MouseButtonEventArgs）执行导航
	/// </summary>
	private static async void SideBarItem_OnClick(object? args) {
		try {
			if (args is not RoutedEventArgs e) {
				return;
			}
			if (e.OriginalSource is FrameworkElement element) {
				// v1.2.11：桌面 Tab 面板显示的是同一棵树（x:Shared=False 资源）——用户点击树项
				// 即表示在浏览"此电脑"的内容，侧边栏高亮切回"此电脑"Tab（与"再点桌面回桌面"对称）。
				// 本方法为 static：从事件源元素向上取宿主窗口（双击/点击两条命令路径都会经过这里）
				var ownerWindow = Window.GetWindow(element) as MainWindow;
				if (ownerWindow != null) {
					ownerWindow.RestoreSidebarSelectionFromDesktop();
				}
				switch (element.DataContext) {
				// 说明：下方 FileListViewItem 分支的去重状态（v1.4.7 F-025）改用 ownerWindow 的实例字段
				case FolderOnlyItem folderOnlyItem when e is MouseButtonEventArgs:  // Double click
					folderOnlyItem.IsExpanded = !folderOnlyItem.IsExpanded;
					break;
				case FileListViewItem fileItem:
					if (e is MouseButtonEventArgs) {
						return;  // 双击的第二拍：导航由 Click 触发，此处只用于文件夹展开
					}
					if (fileItem.IsFolder) {
						// 双击会产生两次 Click（间隔极短），若不去重会连续发起两次目录加载
						// （第 2 次会取消第 1 次，结果是正确的但白白多做一轮准备工作：
						// 取消遍历、重建列表、刷新 UI）。用"同路径 + 时间窗"去重
						// v1.4.7（F-025）：去重状态改按窗口（实例字段）——原静态字段跨窗口共享 500ms 去重窗
						var now = DateTime.UtcNow;
						if (ownerWindow != null && fileItem.FullPath == ownerWindow.lastSideBarNavPath &&
						    (now - ownerWindow.lastSideBarNavTime).TotalMilliseconds < 500d) {
							ownerWindow.lastSideBarNavTime = now;
							return;
						}
						if (ownerWindow != null) {
							ownerWindow.lastSideBarNavPath = fileItem.FullPath;
							ownerWindow.lastSideBarNavTime = now;
						}
						var selectedTab = FileTabControl.FocusedTabControl?.SelectedTab;
						if (selectedTab != null) {
							await selectedTab.LoadDirectoryAsync(fileItem.FullPath);
						}
					} else {
						try {
							var psi = new ProcessStartInfo {
								FileName = fileItem.FullPath,
								UseShellExecute = true,
								WorkingDirectory = Path.GetDirectoryName(fileItem.FullPath) ?? ""
							};
							// 加括号：原 (LeftShift || RightShift && IsExecutable) 优先级导致仅左 Shift 也对非可执行文件加 runas
							if ((Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) && fileItem is FileItem { IsExecutable: true }) {
								psi.Verb = "runas";
							}
							Process.Start(psi);
						} catch (Exception ex) {
							if (ex is Win32Exception { ErrorCode: -2147467259 }) {  // 操作被用户取消
								return;
							}
							Hc.MessageBox.Error(ex.Message, "FailedToOpenFile".L());
						}
					}
					break;
				}
			}
		} catch (Exception ex) {
			App.Log("[MainWindow] 侧边栏点击处理失败: " + ex.Message);
		}
	}

	/// <summary>
	/// v0.4：侧栏头部「收起侧栏」按钮（原 ThisPCCollapseAllButton_OnClick「折叠全部」已移除）。
	/// 本方法不改列宽、不写配置：只把 SelectedIndex 置 -1，收起的全部状态变化（列宽 → 图标条宽度、
	/// 持久化 IsSidebarOpen=false、sidebarCollapsed 标志）统一由 OnSidebarSelectionChanged 处理——
	/// 与"重复点击已选中的此电脑图标"（FluentTabControl.CanDeselect）走同一条路径，保持单一状态来源。
	/// 已经收起时（SelectedIndex 本就为 -1）重复点击不做任何事（内容面板此时被裁剪，按钮本身点不到）。
	/// </summary>
	private void SidebarCollapseButton_OnClick(object sender, RoutedEventArgs e) {
		if (SidebarTabControl.SelectedIndex != -1) {
			SidebarTabControl.SelectedIndex = -1;
		}
	}

	private void OnDragAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
		DragMove();
	}

	private bool loaded;
	private const double SidebarDefaultWidth = 300;

	/// <summary>
	/// v0.4：侧栏「抽屉」收起态列宽 —— 等于图标条宽度（两枚 TabItem Width=50）。
	/// FluentTabControl 模板 = [列0 Auto：图标条(此电脑/桌面两个 TabItem，各宽 50)] + [列1 *：ContentPanel]，
	/// 故列宽收到 50 时 ContentPanel 分配到的宽度为 0（ClipToBounds 裁掉），窗口里只剩 50px 图标条；
	/// 点任一图标（选中某个 Tab）即恢复收起前的宽度（见 OnSidebarSelectionChanged 的恢复分支）
	/// </summary>
	private const double SidebarCollapsedWidth = 50;

	/// <summary>
	/// v0.4：侧栏「抽屉」当前是否处于收起态（列宽 = SidebarCollapsedWidth、SelectedIndex = -1、图标条可见）。
	/// 写入点只有两处：OnWindowLoaded（按配置初始化）与 OnSidebarSelectionChanged（选中/取消选中切换）。
	/// 读取点：OnSidebarSelectionChanged（决定是否需要重算列宽以恢复）、SidebarSplitter_OnPreviewMouseDown（收起态禁止拖动）。
	/// 不用"列宽 &lt; SidebarMinWidth"推断：拖动过程中列宽会短暂落在中间值（如被夹到 SidebarMinWidth/2），
	/// 标志位跟随 SelectedIndex 的状态，语义更确定
	/// </summary>
	private bool sidebarCollapsed;

	// v1.2.8（V128-03）：桌面导航去重为实例级——static 版本会导致"A 窗口点击桌面后 500ms 内
	// B 窗口点击不导航"的跨窗口互斥；仅 UI 线程访问，无需同步
	private string? lastDesktopNavPath;
	private DateTime lastDesktopNavTime;

	/// <summary>
	/// v1.2.8：侧边栏状态恢复——由窗口 Loaded 显式触发（见构造函数挂载 OnWindowLoaded），
	/// 不再依赖"首次 SelectionChanged 事件"这一时机不确定的回调。恢复内容与旧版首次事件分支一致：
	/// IsSidebarOpen + SidebarIndex（含桌面 Tab 映射）+ 宽度；恢复完成才置 loaded——
	/// 恢复过程自身触发的 SelectionChanged 在 loaded==false 下不做任何状态保存。
	/// 实测时序（Show → TabControl 对首个 Tab 的 auto-select 事件 → Loaded → ContentRendered）：
	/// Loaded 晚于 auto-select（结果不被覆盖）、早于首帧渲染（无闪动）、布局已完成（宽度可用）。
	/// </summary>
	private void OnWindowLoaded(object sender, RoutedEventArgs e) {
		if (configure.LoadBoolean("IsSidebarOpen")) {
			var index = configure.LoadInt("SidebarIndex");
			// v1.2.8：桌面 Tab（索引 1）是瞬时入口、不参与状态恢复。
			// v1.2.7 及更早该索引是回收站——升级后若直接恢复为桌面 Tab，会触发下方桌面分支误导航，
			// 故一律映射为 0（不恢复桌面 Tab 选中）
			if (index == 1) {
				index = 0;
			}
			SidebarTabControl.SelectedIndex = index;
			sidebarCollapsed = false;
			UpdateSidebarColumnDefinitionWidth();
		} else {
			// v0.4：收起态 = 「抽屉」关闭 —— 列宽收到图标条宽度（50）而不是隐藏整个侧栏（旧的 0/Auto）：
			// 图标条（此电脑 / 桌面两枚 TabItem）常驻可见可点，点任一图标即恢复展开（见 OnSidebarSelectionChanged）
			SidebarTabControl.SelectedIndex = -1;
			sidebarCollapsed = true;
			SidebarColumnDefinition.Width = new GridLength(SidebarCollapsedWidth);
		}
		loaded = true;
	}

	private void UpdateSidebarColumnDefinitionWidth() {
		// 原实现只处理"过小"不处理"过大"：在宽屏把侧边栏拖到 2500px 后保存，
		// 下次以较小分辨率/较小窗口启动时，主内容区会被挤到 0 宽，
		// 而 GridSplitter 落在窗口可视范围之外，用户无法再拖回来（只能收起侧边栏自救）。
		// 这里按窗口实际宽度设上界
		var width = configure.LoadDouble("SidebarWidth");
		if (width < SidebarMinWidth) {
			width = SidebarDefaultWidth;
		}
		width = Math.Min(width, GetMaxSidebarWidth());
		SidebarColumnDefinition.Width = new GridLength(width);
	}

	private void OnSidebarSelectionChanged(object sender, SelectionChangedEventArgs e) {
		var sidebar = (TabControl)sender;
		if (loaded) {
			if (sidebar.SelectedIndex == -1) {
				// v0.4：收起 = 「抽屉」关闭 —— 列宽收到图标条宽度（50），不再隐藏整个侧栏（旧的 0/Auto）：
				// 图标条（此电脑 / 桌面）保持可见可点，是再次展开的唯一入口
				configure.Save("IsSidebarOpen", false);
				sidebarCollapsed = true;
				SidebarColumnDefinition.Width = new GridLength(SidebarCollapsedWidth);
			} else {
				// v0.4：把"是否桌面 Tab"与"是否需要恢复列宽"拆成两件事——
				// 桌面 Tab 仍不写 SidebarIndex（索引 1 是瞬时入口，见 OnWindowLoaded 的 index==1 映射，防启动恢复误入桌面），
				// 但"收起态点桌面图标"必须能恢复列宽（旧实现整段被 !ReferenceEquals 包住 → 桌面图标在收起态下恢复不了宽度）
				var isActiveTab = !ReferenceEquals(sidebar.SelectedItem, DesktopTabItem);
				var wasCollapsed = sidebarCollapsed;
				if (isActiveTab) {
					configure.Save("SidebarIndex", sidebar.SelectedIndex);
				}
				// 旧行为保留（v1.2.11）：已展开态下"此电脑 ↔ 桌面"切换不重算面板宽度（同一面板、宽度需求相同，重算只会闪动）；
				// 只有在"非桌面 Tab 选中"或"从收起态恢复"时才落配置并重算宽度（把 50 恢复成配置的 SidebarWidth）
				if (isActiveTab || wasCollapsed) {
					configure.Save("IsSidebarOpen", true);
					UpdateSidebarColumnDefinitionWidth();
				}
				sidebarCollapsed = false;
			}
			// v1.2.11：桌面 Tab 常驻选中时，已展开态下走以上分支之外——不保存状态、也不重算面板宽度
			// （桌面面板与本电脑面板同构、宽度需求相同，重算只会引发闪动）
		}
		// v1.2.8：原"启动恢复"else 分支已上移至 OnWindowLoaded。Loaded 之前触发的事件
		// （如窗口显示时 TabControl 对首个 Tab 的 auto-select）一律不做状态处理。
		// 不保留空壳 else 防御分支：恢复完成后 loaded 恒为 true，该路径在正常生命周期中永不执行，
		// 空壳只会掩盖未来引入的时机错误

		// v1.2.11：v1.2.8 的"桌面 Tab 瞬时选中 + 导航后立即恢复原选中"（方案 A）已移除——
		// 该恢复让桌面图标的高亮（背景 + 左侧指示条）被毫秒级撤销，用户看不到任何选中特征
		// （实机反馈确认）。现在桌面 Tab 常驻选中（与"此电脑"对称），导航入口移至其 Header 的
		// 点击事件（DesktopTabItem_OnClick）：已选中状态下重复点击不再触发 SelectionChanged，
		// 由点击事件负责"再次回到桌面"；点击树节点时高亮切回本电脑（见 SideBarItem_OnClick）
	}

	/// <summary>
	/// v1.2.11：桌面 Tab 的点击入口（Header 的 MouseLeftButtonUp）。
	/// 桌面 Tab 改为常驻选中后，"已选中时重复点击"不再触发 SelectionChanged，
	/// 因此导航不能挂在选中变化上、必须由本事件承担（首次点击选中后同样经此触发导航；
	/// 两条路径叠加的极端情况由 500ms 去重覆盖——见 lastDesktopNavPath 字段）。
	/// 挂在 Header 而非 TabItem：Header 的 SimplePanel 已设 Background=Transparent 参与命中测试，
	/// 点击图标或其周围区域均可触发
	/// </summary>
	private void DesktopTabItem_OnClick(object sender, MouseButtonEventArgs e) {
		try {
			var desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
			if (string.IsNullOrEmpty(desktopPath) || !Directory.Exists(desktopPath)) {
				// 极少数受限环境可能取不到/不存在桌面目录：记日志并跳过导航
				App.Log("[MainWindow] 桌面路径不可用，跳过导航: " + desktopPath);
				return;
			}
			// 兜底：若点击发生在"未选中"状态（正常情况下 FluentTabControl 的选中逻辑已先行处理），
			// 确保桌面 Tab 处于选中态，使高亮反馈与导航行为一致
			if (!ReferenceEquals(SidebarTabControl.SelectedItem, DesktopTabItem) && SidebarTabControl.Items.Contains(DesktopTabItem)) {
				SidebarTabControl.SelectedItem = DesktopTabItem;
			}
			// 去重：连续快速点击（或选中变化 + 点击双路径叠加）时跳过重复导航，
			// 避免 LoadDirectoryAsync 做"取消上一轮 + 重新加载"的无用功
			var now = DateTime.UtcNow;
			if (desktopPath == lastDesktopNavPath && (now - lastDesktopNavTime).TotalMilliseconds < 500d) {
				lastDesktopNavTime = now;
				return;
			}
			lastDesktopNavPath = desktopPath;
			lastDesktopNavTime = now;
			var selectedTab = FileTabControl.FocusedTabControl?.SelectedTab;
			if (selectedTab == null) {
				return;
			}
			// 在 UI 线程发起（LoadDirectoryAsync 首个 await 前会操作 WPF 对象，不能丢到线程池），
			// 异常在本地函数内消化：异常逃逸会进 DispatcherUnhandledException
			// （App 对该事件设 Handled=false → 进程立即终止）
			async Task NavigateToDesktopAsync() {
				try {
					await selectedTab.LoadDirectoryAsync(desktopPath);
				} catch (Exception ex) {
					App.Log("[MainWindow] 导航到桌面失败: " + ex.Message);
				}
			}
			_ = NavigateToDesktopAsync();
		} catch (Exception ex) {
			// 点击处理器位于输入事件路径：任何异常都必须本地消化（同上）
			App.Log("[MainWindow] 桌面点击处理异常: " + ex.Message);
		}
	}

	/// <summary>
	/// v1.2.11：侧边栏高亮若停在"桌面"Tab，切回"此电脑"Tab（首个 Tab）。
	/// 由树节点点击触发——桌面面板显示的是同一棵树（x:Shared=False 资源），用户点击树项
	/// 即表示在浏览"此电脑"的内容，选中态应回到本电脑（与"再点桌面图标才回桌面"对称）。
	/// 切换本身会触发 OnSidebarSelectionChanged（非桌面分支 → 正常保存 SidebarIndex 与面板宽度）
	/// </summary>
	private void RestoreSidebarSelectionFromDesktop() {
		if (ReferenceEquals(SidebarTabControl.SelectedItem, DesktopTabItem) && SidebarTabControl.Items.Count > 0) {
			SidebarTabControl.SelectedItem = SidebarTabControl.Items[0];
		}
	}

	private bool mouseDownOnSidebar;
	private double sidebarStartOffset;
	private const double SidebarMinWidth = 200;

	/// <summary>
	/// 侧边栏宽度上限：窗口宽度的 80%。
	/// 目的：保证主内容区始终留有可用空间，且 GridSplitter 不会跑到窗口之外
	/// （否则用户拖宽后无法再拖回来）。窗口宽度按当前实际宽度计算，
	/// 避免在宽屏设置的宽度在窄屏启动时把内容区挤没
	/// </summary>
	private double GetMaxSidebarWidth() {
		var windowWidth = ActualWidth > 0 ? ActualWidth : Width;
		if (double.IsNaN(windowWidth) || windowWidth <= 0) {
			windowWidth = SystemParameters.WorkArea.Width;
		}
		return Math.Max(SidebarMinWidth, windowWidth * 0.8d);
	}

	/// <summary>
	/// 当拖动至MinWidth之后，会吸附，之后如果继续小于一半，就折叠，大于一半，就展开
	/// </summary>
	/// <param name="sender"></param>
	/// <param name="e"></param>
	/// <exception cref="NotImplementedException"></exception>
	private void SidebarSplitter_OnPreviewMouseDown(object sender, MouseButtonEventArgs e) {
		// v0.4：收起态（抽屉关闭，列宽 = 图标条 50）禁止拖动分栏条：
		// 否则会把 50 直接拖开/吸附到 SidebarMinWidth，绕过"点图标展开"的恢复路径，
		// 且拖动中的中间宽度会被写进 SidebarWidth 缓冲（脏宽度）。
		// 事件仍标记 Handled —— 否则 GridSplitter（Thumb）的内建拖动会接手并改列宽
		if (!sidebarCollapsed && (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)) {
			mouseDownOnSidebar = true;
			var splitter = (GridSplitter)sender;
			splitter.CaptureMouse();
			sidebarStartOffset = SidebarColumnDefinition.ActualWidth - e.GetPosition(this).X;
		}
		e.Handled = true;
	}

	private void SidebarSplitter_OnPreviewMouseMove(object sender, MouseEventArgs e) {
		if (mouseDownOnSidebar) {
			var isOpen = SidebarTabControl.SelectedIndex != -1;
			// 拖动时即钳制上界：否则用户可以把侧边栏拖到远超窗口宽度，
			// 保存后再启动会得到"内容区宽 0 + 分割条在窗口外"的不可用布局
			var width = Math.Min(sidebarStartOffset + e.GetPosition(this).X, GetMaxSidebarWidth());
			if (width > SidebarMinWidth / 2) {
				if (!isOpen) {
					var index = configure.LoadInt("SidebarIndex");
					// v1.2.8：索引 1 现在是桌面 Tab（瞬时入口；旧配置中曾是回收站）——不恢复选中，映射为 0。
					// 否则拖拽展开的瞬间会真选中桌面 Tab，误触发"导航到桌面"并被立即取消选中
					if (index == 1) {
						index = 0;
					}
					SidebarTabControl.SelectedIndex = index <= -1 ? 0 : index;
				}
				if (width > SidebarMinWidth) {
					SidebarColumnDefinition.Width = new GridLength(width);
				} else {
					SidebarColumnDefinition.Width = new GridLength(SidebarMinWidth);
				}
			} else if (isOpen) {
				SidebarTabControl.SelectedIndex = -1;
			}

			if (isOpen) {
				configure.SaveToBuffer("SidebarWidth", width);
			}
		}
		e.Handled = true;
	}

	private void SidebarSplitter_OnPreviewMouseUp(object sender, MouseButtonEventArgs e) {
		if (mouseDownOnSidebar && e.ChangedButton is MouseButton.Left or MouseButton.Right) {
			mouseDownOnSidebar = false;
		}
		var splitter = (GridSplitter)sender;
		splitter.ReleaseMouseCapture();
		e.Handled = true;
	}

	private void TabItem_OnDragEnter(object sender, DragEventArgs e) {
		var tabItem = sender.FindParent<TabItem>();
		if (tabItem != null) {
			SidebarTabControl.SelectedItem = tabItem;
		}
	}

	/// <summary>
	/// 清除TextBox的焦点
	/// </summary>
	/// <param name="sender"></param>
	/// <param name="e"></param>
	private void MainWindow_OnPreviewMouseDown(object sender, MouseButtonEventArgs e) {
		// v1.2.25（用户反馈根因修复）：原判定 `e.OriginalSource.FindParent<TextBox>()` 沿**视觉树**向上查找，
		// 而点击文本框内的**文字**时 OriginalSource 是内容元素（Run/文本层，不在视觉树链上）→
		// 查找失败 → 被误判为"点击了文本框之外" → 强制清除键盘焦点（Keyboard.ClearFocus）→
		// 重命名编辑框失焦，被"失焦即提交"逻辑关闭（用户现象："点击重命名文字，编辑框就没了"）。
		// 现改用 FindAncestor（视觉树 + 逻辑树 + 内容元素父级，见 Utils/Extensions），正确覆盖"点击文字内容"的路径。
		if (Keyboard.FocusedElement is TextBox && e.OriginalSource.FindAncestor<TextBox>() == null) {
			ClearTextBoxFocus();
		}
	}

	public void ClearTextBoxFocus() {
		FocusManager.SetFocusedElement(this, null);
		Keyboard.ClearFocus();
	}

	private void SettingsButton_OnClick(object sender, RoutedEventArgs e) {
		// v1.4.7（F-024）：每次新建 SettingsPanel（构造仅 InitializeComponent + 绑 Categories，成本可接受）——
		// 原静态单例在"A 窗设置对话框未关（PushFrame 嵌套消息循环下 B 窗仍可交互）时 B 窗点设置 →
		// dialog.Content = SettingsPanel → InvalidOperationException（已是其它元素的逻辑子级）→ 进程终止"。
		// 附带收益：无需再手动 dialog.Content = null 解除父子关系
		var dialog = new ContentDialog {
			Title = "Settings".L(),
			Content = new SettingsPanel()
		};
		dialog.Show(this);
	}

	#endregion

	#region Overrides

	protected override void OnClosing(CancelEventArgs e) {
		base.OnClosing(e);
		if (SplitGrid.FileTabControl.TabItems.Count > 1 || SplitGrid.AnySplitScreen) {
			if (!ContentDialog.ShowWithDefault(Settings.CommonSettings.DontAskWhenClosingMultiTabs, "#YouHaveOpenedMoreThanOneTab".L())) {
				e.Cancel = true;
			}
		}
	}

	protected override void OnClosed(EventArgs e) {
		base.OnClosed(e);
		// v1.4.7（PF-008）：不再订阅 Settings.ThemeChanged（改由 App 统一订阅并遍历窗口）

		// 显式移除窗口消息钩子（成对管理，不依赖 HwndSource 随窗口销毁）
		Hwnd.RemoveHook(WndProc);

		All.Remove(this);
		SplitGrid.Close();
		if (All.Count == 0) {
			FrequentTimer.Stop();
			// v1.4.7（F-026）：原实现只在 All.Count==0 时停 FrequentTimer，SleepCheckTimer 从不 Stop
			// （与构造处"按窗口数管理"的注释不符）→ 托盘常驻时每 30s 空转
			SleepCheckTimer.Stop();
		}
	}

	protected override void OnStateChanged(EventArgs e) {
		base.OnStateChanged(e);
		IsMaximized = WindowState == WindowState.Maximized;
	}

	protected override void OnLocationChanged(EventArgs e) {
		base.OnLocationChanged(e);
		configure.SaveToBuffer("WindowLeft", (int)Left);
		configure.SaveToBuffer("WindowTop", (int)Top);
	}

	protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) {
		base.OnRenderSizeChanged(sizeInfo);
		if (sizeInfo.WidthChanged && (int)sizeInfo.NewSize.Width != (int)sizeInfo.PreviousSize.Width) {
			configure.SaveToBuffer("WindowWidth", (int)sizeInfo.NewSize.Width);
		}
		if (sizeInfo.HeightChanged && (int)sizeInfo.NewSize.Height != (int)sizeInfo.PreviousSize.Height) {
			configure.SaveToBuffer("WindowHeight", (int)sizeInfo.NewSize.Height);
		}
	}

	/// <summary>
	/// 是否打开了任何对话框？或者正在添加书签？
	/// </summary>
	private bool IsAnyDialogShown => RootPanel.Children.Count > 2;

	/// <summary>
	/// v1.3.0（P0 修复，数据安全）：键盘操作的目标标签页 —— **焦点窗格优先**。
	///
	/// 原实现一律取 `FileTabControl.MouseOverTabControl`（鼠标悬停的窗格），而该静态值只在窗格
	/// MouseEnter 时更新，与 Windows 资源管理器"键盘操作作用于焦点窗格"的语义相反。
	/// 后果（分屏 / 多窗口均命中）：先选中 B 窗格的文件、再把鼠标移到 A 窗格按 Shift+Delete，
	/// 删除的是 **A 的选中项** —— 永久删除、不可恢复。
	///
	/// 现改为：优先取**键盘焦点**所在窗格；焦点不在任何文件列表（停在地址栏/工具栏等）时，
	/// 才回退到鼠标悬停窗格，保留"鼠标在哪就操作哪"的既有便利。
	/// </summary>
	private static ViewModels.FileTabViewModel? GetKeyboardTargetTab() {
		if (Keyboard.FocusedElement is DependencyObject focused) {
			var listView = focused.FindAncestor<FileListView>();
			if (listView?.ViewModel is { } focusedTab) {
				return focusedTab;
			}
		}
		// v1.4.7（PF-005）：回退统一解析入口（焦点元素所在窗格 > FocusedTabControl > MouseOverTabControl）
		return FileTabControl.ResolveCurrentTabControl()?.SelectedTab;
	}

	protected override void OnKeyDown(KeyEventArgs e) {
		// v1.4.7（PF-003）：文本输入焦点（地址栏 / 内联重命名编辑框等 TextBox）下不拦截窗口快捷键——
		// 原实现只判 IsAnyDialogShown：地址栏或重命名编辑中按 Ctrl+W（误关标签）、F5（先把半截名字
		// CommitRename 再刷新）、Ctrl+I、Alt+←→↑ 都会误触发（与 OnPreviewTextInput 的排除口径一致）
		if (Keyboard.FocusedElement is TextBox or AddressBar) {
			base.OnKeyDown(e);
			return;
		}
		var handled = true;
		if (!IsAnyDialogShown) {
			var mouseOverTab = GetKeyboardTargetTab();   // v1.3.0 P0：焦点窗格优先，避免分屏删错文件
			if (mouseOverTab == null) {
				// 无目标标签页（标签全部关闭、句柄切换等瞬态）：原实现让 handled 保持初值 true，
				// 会把 Tab/Esc/F5 等所有按键统统吞掉，窗口表现为"按键失灵"。
				// 此时应放行，交回系统默认处理
				handled = false;
			} else {
				if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control) {
					switch (e.Key) {
					// Ctrl+Z 不在此处理（原空 case 会吞掉撤销键），走 default 不置 Handled
					case Key.X:
						mouseOverTab.FileItemCommand.Execute("Cut");
						break;
					case Key.C:
						mouseOverTab.FileItemCommand.Execute("Copy");
						break;
					case Key.V:
						mouseOverTab.FileItemCommand.Execute("Paste");
						break;
					case Key.A:
						mouseOverTab.FileListView?.SelectAll();
						break;
					case Key.I:
						mouseOverTab.FileListView?.InverseSelection();
						break;
					case Key.W:
						mouseOverTab.OwnerTabControl.CloseTab(mouseOverTab);
						break;
					default:
						handled = false;
						break;
					}
				} else if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) {
					switch (e.SystemKey) {
					case Key.Left:
						mouseOverTab.GoBackAsync();
						break;
					case Key.Right:
						mouseOverTab.GoForwardAsync();
						break;
					case Key.Up:
						mouseOverTab.GoToUpperLevelAsync();
						break;
					default:
						handled = false;
						break;
					}
				} else {
					switch (e.Key) {
					case Key.Enter:
						mouseOverTab.FileItemCommand.Execute("Open");
						break;
					case Key.Delete:
						mouseOverTab.FileItemCommand.Execute("Delete");
						break;
					case Key.Back:
						mouseOverTab.GoBackAsync();
						break;
					case Key.F5:
						// v1.4.4：F5 刷新焦点窗格当前目录（对齐资源管理器习惯）。
						// 只在无修饰键时拦截；Ctrl+F5 等组合继续走 default 放行
						mouseOverTab.Refresh();
						break;
					default:
						handled = false;
						break;
					}
				}
			}
		} else {
			handled = false;
		}
		e.Handled = handled;
		base.OnKeyDown(e);
	}

	protected override void OnPreviewTextInput(TextCompositionEventArgs e) {
		if (!IsAnyDialogShown && !string.IsNullOrWhiteSpace(e.Text) && e.OriginalSource is not TextBox and not AddressBar) {
			// v1.4.7（F-020）：键盘输入的类型定位目标改取"焦点窗格优先"（与 F-005 同源）——
			// 原用 MouseOverTabControl（悬停窗格）：焦点在 B、鼠标在 A 时打字会把焦点拽到 A 并定位
			var targetTab = GetKeyboardTargetTab();
			var fileListView = targetTab?.FileListView;
			if (fileListView != null) {
				fileListView.Focus();
				fileListView.SelectByText(e.Text);
			}
		}
	}

	/// <summary>
	/// v1.4.7 返工（.NET 9 兼容兜底）：窗口级拖放状态（DragDropPatchAvailable == false 时使用）。
	/// dragFallbackActivity：每次 PreviewDragEnter/PreviewDragOver 递增，用于识别"假离境后又有新活动"；
	/// dragFallbackLeavePending：已排入一次离开确认（Dispatcher Background），避免重复排入。
	/// </summary>
	private int dragFallbackActivity;
	private bool dragFallbackLeavePending;

	protected override void OnPreviewDragEnter(DragEventArgs e) {
		if (DataObjectContent.DragDropPatchAvailable) {
			if (DataObjectContent.IsWindowDragEnter) {  // 只有首次进入Window才触发
				DataObjectContent.HandleDragEnter(e);
			}
		} else {
			// 降级路径：窗口级 PreviewDragEnter 在每次子元素切换（隧道）都会触发，不能每次都重建预览；
			// 以"Drag 为空"判首次进入窗口（HandleDragEnter 后 Drag 恒非空，离窗/落下时被清理）
			dragFallbackActivity++;
			dragFallbackLeavePending = false;
			if (DataObjectContent.Drag == null) {
				DataObjectContent.HandleDragEnter(e);
			}
		}

		base.OnPreviewDragEnter(e);
	}

	protected override void OnDragEnter(DragEventArgs e) {
		base.OnDragEnter(e);
		e.Effects = DragDropEffects.None;
		e.Handled = true;
	}

	protected override void OnPreviewDragOver(DragEventArgs e) {
		if (!DragFilesPreview.IsInternalDrag) {
			DragFilesPreview.MoveWithCursor();
		}
		if (!DataObjectContent.DragDropPatchAvailable) {
			// 降级路径：DragOver 表明拖放仍在窗口内（取消可能尚未执行的离开确认），并保底建立 Drag 数据
			dragFallbackActivity++;
			dragFallbackLeavePending = false;
			if (DataObjectContent.Drag == null) {
				DataObjectContent.HandleDragEnter(e);
			}
		}

		base.OnPreviewDragOver(e);
	}

	protected override void OnDragOver(DragEventArgs e) {
		base.OnDragOver(e);
		DragFilesPreview.Singleton.DragDropEffect = DragDropEffects.None;
		e.Effects = DragDropEffects.None;
		e.Handled = true;
	}

	protected override void OnPreviewDrop(DragEventArgs e) {
		DragFilesPreview.HidePreview();
		if (!DataObjectContent.DragDropPatchAvailable) {
			// 降级路径：Drop 之后 OLE 不会再发 DragLeave —— 延迟一拍清掉本次窗口级拖放数据，
			// 避免下次拖入因 Drag 仍非空被误判为"仍在窗口内"；必须延迟到内层 OnDrop 用完 Drag 之后
			Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
				if (!DataObjectContent.DragDropPatchAvailable && DataObjectContent.Drag != null) {
					DataObjectContent.HandleDragLeave();
				}
			}));
		}
		base.OnPreviewDrop(e);
	}

	protected override void OnPreviewDragLeave(DragEventArgs e) {
		if (DataObjectContent.DragDropPatchAvailable) {
			if (DataObjectContent.IsWindowDragLeave) { // 只有当真正离开了窗口，才取消显示
				DataObjectContent.HandleDragLeave();
			}
		} else if (!dragFallbackLeavePending) {
			// 降级路径：WPF 的 DragLeave 在子元素切换（假离境）时同样触发，无法同步判定"真正离开窗口"；
			// 延迟一拍：若此后没有新的 DragEnter/DragOver（活动号未变），视为窗口级离开并清理 Drag/预览
			dragFallbackLeavePending = true;
			var activity = dragFallbackActivity;
			Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
				if (!DataObjectContent.DragDropPatchAvailable && dragFallbackLeavePending && dragFallbackActivity == activity) {
					dragFallbackLeavePending = false;
					DataObjectContent.HandleDragLeave();
				}
			}));
		}

		base.OnPreviewDragLeave(e);
	}

	#endregion

	#region 控制按钮

	private void MinimizeWindowButton_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
		// 按下立即最小化：窗口最小化时 MouseUp 会在窗口外丢失，
		// 若依赖 Click 事件，按钮可能卡在 IsPressed 状态导致后续点击无效
		e.Handled = true;
		WindowState = WindowState.Minimized;
	}

	public static readonly DependencyProperty IsMaximizedProperty = DependencyProperty.Register(
		nameof(IsMaximized), typeof(bool), typeof(MainWindow), new PropertyMetadata(default(bool), IsMaximized_OnChanged));

	private static void IsMaximized_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var window = (MainWindow)d;
		if (window.WindowState == WindowState.Minimized) {
			return;
		}
		var isMaximized = (bool)e.NewValue;
		window.configure.Save("WindowMaximized", isMaximized);
		if (isMaximized) {
			window.WindowState = WindowState.Maximized;
			window.BorderThickness = new Thickness(8);
		} else {
			window.WindowState = WindowState.Normal;
			window.BorderThickness = new Thickness(1);
		}
	}

	public bool IsMaximized {
		get => (bool)GetValue(IsMaximizedProperty);
		set => SetValue(IsMaximizedProperty, value);
	}

	private void CloseWindowButton_OnClick(object sender, RoutedEventArgs e) {
		Close();
	}

	#endregion
}