#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ExplorerX.Shell32;
using static ExplorerX.Shell32.PreviewHandlerInterop;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 文件预览承载控件。
/// 优先使用系统预览处理器（与资源管理器"预览窗格"同一机制，可预览图片/文本/Office/PDF 等
/// 系统已注册预览处理器的类型）；若系统没有对应处理器，则退回内置预览（图片、文本），
/// 仍不支持时提示暂无预览。
/// </summary>
public sealed class FilePreviewHost : HwndHost {
	private const string WindowClassName = "ExplorerXPreviewHost";

	private IntPtr hwndHost;
	private IPreviewHandler? previewHandler;
	private string? currentPath;

	/// <summary>
	/// 当前 DPI 缩放（1.0 = 100%）。
	/// IPreviewHandler 的 SetWindow/SetRect 要求"物理像素"矩形，而 WPF 的 ActualWidth/ActualHeight
	/// 是设备无关单位（DIP）：高缩放屏（125%/150%）下不换算会让预览窗口比可视区小/偏，
	/// 表现为预览空白或内容缩成一条竖带（处理器窗口被压成错误矩形后的残影）。
	/// 构建窗口（此时已进入布局，可安全查询 DPI）与尺寸变化时刷新。
	/// </summary>
	private double dpi = 1.0;

	private int Physical(double dipValue) => (int)Math.Max(1, Math.Round(dipValue * dpi));

	/// <summary>
	/// 上一次已下发的 SetRect 尺寸（物理像素；-1 = 未下发过）——v1.2.15 去抖用。
	/// 背景：跨进程 SetRect 会引发处理器侧窗口调整，其布局通知可能回馈到宿主窗口，
	/// 形成高频调用放大（实测无去抖时 12 秒内触发 1100+ 次跨进程调用，约 120 次/秒）。
	/// 尺寸未变时跳过下发，保留 DPI 变化 / 真实尺寸变化时的刷新能力。
	/// </summary>
	private int lastSetRectW = -1;
	private int lastSetRectH = -1;

	/// <summary>
	/// 宿主窗口尚未创建时收到的预览请求。
	/// 面板首次打开时，HwndHost 的原生窗口要等布局阶段才创建，
	/// 若此时直接加载会因句柄为空而失败，故暂存路径、待窗口建好后补加载。
	/// </summary>
	private string? pendingPath;

	/// <summary>v1.4.7（PF-021）：暂存的"是否目录"提示（调用方已知，避免同步 Directory.Exists）</summary>
	private bool? pendingIsDirectory;

	/// <summary>
	/// v1.4.7（PF-021）：预览处理器延迟加载的代次号 —— 每次 Show/ClearPreview 递增，
	/// 排队的 Background 加载回调发现代次不符即放弃（快速连选时旧预览不覆盖新预览）。
	/// </summary>
	private int previewGeneration;

	/// <summary>内置回退预览（图片 / 文本）由外层面板显示，此处仅在无系统处理器时置位</summary>
	public event Action<string>? FallbackRequested;
	public event Action? PreviewCleared;
	/// <summary>v1.4.7（PF-021）：系统预览处理器加载成功（外层可收起"加载中"占位）</summary>
	public event Action? PreviewShown;


	protected override HandleRef BuildWindowCore(HandleRef hwndParent) {
		// 先取 DPI 再建窗口：宿主窗口尺寸必须按物理像素创建
		dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
		hwndHost = CreateWindowEx(
			0, WindowClassName, string.Empty,
			WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
			0, 0, Physical(ActualWidth), Physical(ActualHeight),
			hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
		if (hwndHost == IntPtr.Zero) {
			// 窗口创建失败（窗口类未注册成功等）：返回父窗口句柄的占位引用，
			// 避免向 WPF 的 HwndHost 返回 Zero 句柄导致渲染异常
			var err = Marshal.GetLastWin32Error();
			App.Log("[Preview] 创建预览宿主窗口失败，错误码=" + err);
			return new HandleRef(this, hwndParent.Handle);
		}
		// 若在窗口创建前就收到了预览请求，这里补加载（延迟到布局完成，确保尺寸已确定）
		if (pendingPath != null) {
			SchedulePendingLoad(0);
		}
		return new HandleRef(this, hwndHost);
	}

	protected override void DestroyWindowCore(HandleRef hwnd) {
		ClearPreview();
		if (hwndHost != IntPtr.Zero && hwnd.Handle == hwndHost) {
			// v1.2.18：销毁前先解挂外部进程（预览器）的子窗口，避免跨进程强制销毁
			DetachForeignChildren(hwndHost);
			DestroyWindow(hwnd.Handle);
		}
		hwndHost = IntPtr.Zero;
	}

	protected override void OnWindowPositionChanged(Rect rcBoundingBox) {
		base.OnWindowPositionChanged(rcBoundingBox);
		// 尺寸变化时同步给预览处理器，否则预览内容会保持原尺寸（出现拉伸或截断）
		if (previewHandler != null && hwndHost != IntPtr.Zero) {
			// DPI 可能在窗口跨屏拖动时变化，顺手刷新
			dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
			var w = Physical(rcBoundingBox.Width);
			var h = Physical(rcBoundingBox.Height);
			// v1.2.15 去抖：尺寸与上次下发相同则跳过——防止 SetRect↔布局 反馈放大成高频跨进程调用
			if (w == lastSetRectW && h == lastSetRectH) {
				return;
			}
			lastSetRectW = w;
			lastSetRectH = h;
			var rect = new RECT {
				Left = 0,
				Top = 0,
				Right = w,
				Bottom = h
			};
			try {
				var hr = previewHandler.SetRect(ref rect);
				if (hr != 0) {
					App.Log("[Preview] SetRect 失败，hr=0x" + hr.ToString("X8") + " rect=" + rect.Right + "x" + rect.Bottom);
				}
			} catch (Exception e) {
				// 处理器可能在 DoPreview 失败后已失效：记录而非崩溃，等下次 Show 重建
				App.Log("[Preview] 调整预览区域异常: " + e.Message);
			}
		}
	}

	/// <summary>
	/// 显示指定路径的预览；空路径表示清空。
	/// v1.4.7（PF-021）：<paramref name="isDirectory"/> 由调用方（选中项 IsFolder）提供，
	/// 不再同步调用 Directory.Exists（UNC/离线网络路径上会阻塞数秒）。
	/// </summary>
	public void Show(string? fullPath, bool? isDirectory = null) {
		if (hwndHost == IntPtr.Zero) {
			// 原生窗口尚未创建（面板刚打开，还在布局阶段）：暂存，待 BuildWindowCore 后补加载
			pendingPath = fullPath;
			pendingIsDirectory = isDirectory;
			if (!string.IsNullOrEmpty(fullPath)) {
				// v1.2.16：若此前因"无预览内容"被隐藏，这里恢复可见以触发窗口重建
				// （BuildWindowCore 会消费 pendingPath 补加载；否则将陷入"永远不重建"的死状态）
				SetHostVisible(true);
			}
			return;
		}
		if (string.Equals(currentPath, fullPath, StringComparison.OrdinalIgnoreCase)) {
			return;  // 同一个文件，无需重载
		}
		ClearPreview();
		currentPath = fullPath;
		if (string.IsNullOrEmpty(fullPath)) {
			SetHostVisible(false);   // v1.2.16：无预览内容时隐藏宿主窗口，避免暴露其下陈旧像素
			PreviewCleared?.Invoke();
			return;
		}
		// 目录不支持预览（v1.4.7 PF-021/QA-Y3：用调用方传入的 IsFolder 判定；
		// 无提示时按"无扩展名即目录"的近似判断，均不做同步 IO）
		var isFolder = isDirectory ?? string.IsNullOrEmpty(Path.GetExtension(fullPath));
		if (isFolder) {
			SetHostVisible(false);   // v1.2.16：同上
			PreviewCleared?.Invoke();
			return;
		}
		// v1.2.16：本次有真实预览内容 → 先确保宿主可见。
		// 关键：上一轮"无内容"路径（清空 / 选中目录 / 系统预览不可用）可能把 Visibility 置为
		// Collapsed，而 Collapsed 元素不参与布局（ActualWidth/ActualHeight 恒为 0），若不先恢复
		// 可见，下面的"待布局"分支会永远命中、延迟回调也永远拿不到非零尺寸 → 预览无限空转、永不加载。
		SetHostVisible(true);
		// 尚未完成首次布局（ActualWidth 仍为 0）：此刻宿主窗口是 1x1，
		// 部分预览处理器按初始矩形布局后不再响应后续 SetRect（表现为内容缩成一条竖带）。
		// 延迟到布局完成后再加载，保证首次 DoPreview 就拿到正确尺寸
		if (ActualWidth < 1 || ActualHeight < 1) {
			pendingPath = fullPath;
			pendingIsDirectory = isDirectory;
			// v1.2.9 B4B-02：延迟补加载路径必须清掉 currentPath——
			// 上面 :119 刚把它设为 fullPath，延迟回调再调 Show(fullPath) 会命中
			// "同一个文件无需重载"的提前 return，预览永不加载（注释宣称的补加载实际空转）。
			// 置空后无论是本回调还是 BuildWindowCore 的补加载，都能通过去重检查真正加载
			currentPath = null;
			SchedulePendingLoad(0);
			return;
		}

		// v1.4.7（F-022）：记录加载前窗口状态（预览器若在 DoPreview 期间把宿主最小化，用于恢复）
		var ownerWindow = Window.GetWindow(this);
		var stateBeforePreview = ownerWindow?.WindowState ?? WindowState.Normal;
		// v1.4.7（PF-021 保守方案）：把"处理器激活 + Initialize + SetWindow + DoPreview"整体延后到
		// Background 优先级执行——先让选中项切换与"加载中"占位完成一次渲染，再进入可能耗时
		// 数百毫秒的同步 COM 链。COM 对象仍在本 UI STA 线程创建（不强搬后台线程：预览处理器是
		// STA 对象，跨套间使用需代理、且可能依赖本线程消息泵，风险不可控）。
		// 代次号保证快速连选时过期的加载不会覆盖新预览。
		var generation = ++previewGeneration;
		Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
			if (generation != previewGeneration || hwndHost == IntPtr.Zero) {
				return;
			}
			if (!string.Equals(currentPath, fullPath, StringComparison.OrdinalIgnoreCase)) {
				return;
			}
			LoadPreviewCore(fullPath, ownerWindow, stateBeforePreview);
		}));
	}

	/// <summary>
	/// v1.4.7（PF-021）：系统预览加载核心（原 Show 的同步 COM 段，现由 Background 回调调用）。
	/// </summary>
	private void LoadPreviewCore(string fullPath, Window? ownerWindow, WindowState stateBeforePreview) {
		if (TryCreate(fullPath, out var handler) && handler != null) {
			try {
				// SetWindow 要求物理像素矩形（见 dpi 字段注释），DIP 直接传入会在高缩放屏错位
				var rect = new RECT {
					Left = 0,
					Top = 0,
					Right = Physical(ActualWidth),
					Bottom = Physical(ActualHeight)
				};
				var hrSet = handler.SetWindow(hwndHost, ref rect);
				if (hrSet != 0) {
					App.Log("[Preview] SetWindow 失败 hr=0x" + hrSet.ToString("X8") + " (" + Path.GetFileName(fullPath) + ")");
				}
				var hr = handler.DoPreview();
				if (hr == 0) {
					previewHandler = handler;
					// v1.2.15：新处理器需按当前尺寸重新下发 SetRect，清空去抖记录
					lastSetRectW = -1;
					lastSetRectH = -1;
					SetHostVisible(true);   // v1.2.16：有预览内容，恢复宿主窗口显示
					// v1.4.7（F-022）：只在 DoPreview 成功后启动短窗守护（原在 TryCreate 之前启动，
					// 预览失败/回退内置预览的路径也在守护）
					GuardHostWindowState(ownerWindow, stateBeforePreview);
					PreviewShown?.Invoke();
					return;
				}
				// DoPreview 失败必须可见：否则"预览空白"无从诊断（原 Debug.WriteLine 在 Release 下丢失）
				App.Log("[Preview] DoPreview 返回 0x" + hr.ToString("X8") + " (" + Path.GetFileName(fullPath) + ")");
				Unload(handler);
			} catch (Exception e) {
				App.Log("[Preview] 系统预览异常: " + e.Message + " (" + Path.GetFileName(fullPath) + ")");
				Unload(handler);
			}
		}
		// 系统预览不可用时走内置预览；隐藏宿主窗口，
		// 避免空宿主暴露其下未被 WPF 重绘的陈旧像素（"预览栏错位"现象）
		SetHostVisible(false);
		FallbackRequested?.Invoke(fullPath);
	}


	private void ClearPreview() {
		// v1.4.7（PF-021）：作废排队中的 Background 预览加载（快速连选/面板关闭时不覆盖新状态）
		previewGeneration++;
		// v1.4.7（F-022）：预览被清空（切选文件/清空选择）时停掉上一轮的宿主窗口守护
		StopHostWindowGuard();
		if (previewHandler != null) {
			// v1.2.18：先把字段置空再卸载。
			// Unload 会让预览器销毁其窗口，期间窗口消息可能重入本类
			// （OnWindowPositionChanged → SetRect / 宿主窗口销毁通知）；
			// 若字段仍指向"正在卸载"的处理器，重入路径会向对方已销毁的窗口发起
			// 跨进程调用 → 访问冲突（实测 CLR 内部错误 0xc0000005 / 事件日志 1023）。
			var handler = previewHandler;
			previewHandler = null;
			Unload(handler);
		}
		currentPath = null;
		// v1.2.15：处理器已卸载，去抖记录一并失效（下次加载需完整下发尺寸）
		lastSetRectW = -1;
		lastSetRectH = -1;
	}

	/// <summary>
	/// v1.2.16：延迟补加载（等布局给出正确尺寸后再走一次 Show）。
	///
	/// 面板刚打开、或宿主窗口刚从 Collapsed 恢复可见时，布局要到下一轮 Layout pass 才生效，
	/// 此刻 ActualWidth/ActualHeight 仍为 0；直接加载会把预览处理器初始化成 1x1 窗口。
	/// 递归重试（Loaded 优先级低于布局），最多 6 轮（约几百毫秒）；超限即放弃，
	/// 避免异常状态下（如窗口被最小化、元素长期不参与布局）无休止空转。
	/// </summary>
	private void SchedulePendingLoad(int attempt) {
		Dispatcher.BeginInvoke(new Action(() => {
			if (pendingPath == null || hwndHost == IntPtr.Zero) {
				return;  // 已被更新的请求取代 / 窗口已销毁（重建时会重新消费 pendingPath）
			}
			if (ActualWidth < 1 || ActualHeight < 1) {
				if (attempt < 6) {
					SchedulePendingLoad(attempt + 1);
				} else {
					App.Log("[Preview] 等待布局超时，放弃本次预览加载");
				}
				return;
			}
			var path = pendingPath;
			var isDir = pendingIsDirectory;
			pendingPath = null;
			pendingIsDirectory = null;
			Show(path, isDir);
		}), System.Windows.Threading.DispatcherPriority.Loaded);
	}

	/// <summary>
	/// v1.2.16：控制宿主窗口的可见性（无预览内容时隐藏）。
	///
	/// 背景：宿主窗口类原设置 hbrBackground = IntPtr.Zero（不擦除背景），且 WPF 的 HwndHost
	/// 会在其区域"挖洞"（该区域不进行 WPF 绘制）。当预览清空（选中文件夹 / 无处理器等）而宿主
	/// 窗口仍可见时，窗口既无内容可绘制、其下又无 WPF 重绘覆盖，于是暴露"列表收缩前绘制在该处
	/// 的陈旧像素"——即用户报告的"预览栏错位"（列表的日期/类型/大小列出现在预览面板区域）。
	///
	/// 隐藏后 WPF 恢复该区域的正常绘制（面板背景可见），内置回退预览（图片/文本/提示）也才能
	/// 显示——它们都是 WPF 元素，只要宿主原生窗口还在，就会被 airspace 遮挡。
	/// 预览就绪时再显示（Show 会在加载前主动恢复可见，避免"永不重建"的死状态）。
	/// </summary>
	private void SetHostVisible(bool visible) {
		// v1.2.18：改用 Hidden（不再用 Collapsed）。
		// 原因：Collapsed 会让元素退出布局（尺寸归零），WPF 随之销毁 HwndHost 原生窗口；
		// 切换预览文件时反复"销毁 / 重建"窗口，实测稳定触发 CLR 内部错误 0xc0000005
		// （Windows 事件日志 .NET Runtime 1023，多版本同地址）。
		// Hidden 保留布局（窗口不销毁，仅隐藏不渲染），WPF 仍会绘制该区域的面板背景，
		// 陈旧像素问题由 hbrBackground（系统窗口色擦除）兜住。
		var target = visible ? Visibility.Visible : Visibility.Hidden;
		if (Visibility != target) {
			App.Log("[Preview] 宿主可见性 " + Visibility + " → " + target
				+ "（窗口=" + (hwndHost != IntPtr.Zero ? "有" : "无") + "，尺寸="
				+ ActualWidth.ToString("F0") + "x" + ActualHeight.ToString("F0") + "）");
			// v1.2.18：隐藏前先把挂在宿主窗口上的外部进程子窗口解挂，避免跨进程销毁冲突
			if (!visible && hwndHost != IntPtr.Zero) {
				DetachForeignChildren(hwndHost);
			}
			Visibility = target;
		}
	}

	/// <summary>
	/// v1.2.18：销毁/隐藏宿主窗口前，把"其它进程"挂在宿主窗口上的子窗口解挂到桌面。
	///
	/// 背景：预览处理器（WPS / Office）是独立进程，其窗口被 SetParent 到宿主窗口；
	/// 宿主窗口被销毁（HwndHost 的 Visibility=Collapsed 会触发销毁重建）时，
	/// 系统会跨进程销毁对方窗口 —— 对方进程可能因此状态损坏（实测：预览频繁切换后
	/// 出现 CLR 内部错误 0xc0000005，见 Windows 事件日志 .NET Runtime 1023）。
	/// 先解挂（SetParent 到桌面）可让预览器按自身逻辑清理窗口，避免被强制销毁。
	/// </summary>
	private void DetachForeignChildren(IntPtr hostHwnd) {
		try {
			var selfPid = (uint)Environment.ProcessId;
			var detached = 0;
			EnumChildWindows(hostHwnd, (child, _) => {
				try {
					GetWindowThreadProcessId(child, out var pid);
					if (pid != 0 && pid != selfPid) {
						SetParent(child, IntPtr.Zero);
						detached++;
					}
				} catch { }
				return true;
			}, IntPtr.Zero);
			if (detached > 0) {
				App.Log("[Preview] 已解挂预览器（外部进程）子窗口 " + detached + " 个");
			}
		} catch (Exception e) {
			App.Log("[Preview] 解挂外部子窗口异常: " + e.Message);
		}
	}

	/// <summary>
	/// v1.2.17：预览加载期间的"宿主窗口最小化守护"。
	///
	/// 背景（用户实测报告）：点击 Excel（xlsx）预览后，本程序有时被最小化到任务栏。
	/// 现场证据：WPS 表格预览器进程（et.exe）的主窗口 XLMAIN 处于"最小化 + 屏幕外(-32000,-32000)"
	/// 状态 —— 这是 WPS 隐藏自身主窗口的标准做法。其实现很可能是
	/// GetAncestor(预览窗口, GA_ROOT) + ShowWindow(SW_MINIMIZE)；
	/// 而预览窗口此刻已被 SetParent 到本程序的预览宿主窗口下，GA_ROOT 解析到的是
	/// 本程序主窗口 → 主窗口被最小化（用户看到的"程序最小化到任务栏"）。
	///
	/// 此处：预览加载后的约 3.5 秒内监测主窗口状态，若被意外最小化则恢复原状态并前置。
	/// 只在预览加载期生效 —— 其它时刻用户主动最小化不受影响。
	///
	/// v1.4.7（F-022）：
	/// 1) 守护定时器改由字段持有，启动前先停掉上一轮（快速切换预览不再叠加多个定时器）；
	/// 2) 只在 DoPreview 成功后启动（详见 Show），且记录加载前的窗口状态作为恢复目标；
	/// 3) 通过"最近是否有用户键鼠输入"识别用户主动最小化（点最小化按钮/任务栏），
	///    命中即停止守护、不强行恢复。
	/// </summary>
	private System.Windows.Threading.DispatcherTimer? hostWindowGuardTimer;
	private Window? guardedHostWindow;
	private WindowState hostWindowRestoreState = WindowState.Normal;
	private bool restoringHostWindow;

	/// <summary>停止宿主窗口守护（停定时器、解绑 StateChanged；重复调用安全）</summary>
	private void StopHostWindowGuard() {
		if (hostWindowGuardTimer != null) {
			try {
				hostWindowGuardTimer.Stop();
			} catch { }
			hostWindowGuardTimer = null;
		}
		if (guardedHostWindow != null) {
			try {
				guardedHostWindow.StateChanged -= GuardedHostWindow_StateChanged;
			} catch { }
			guardedHostWindow = null;
		}
		restoringHostWindow = false;
	}

	/// <summary>
	/// v1.4.7（F-022）：启动宿主窗口守护。<paramref name="owner"/> 为宿主窗口，
	/// <paramref name="restoreTo"/> 为预览加载前的窗口状态（仅在 Normal/Maximized 时守护）。
	/// </summary>
	private void GuardHostWindowState(Window? owner, WindowState restoreTo) {
		StopHostWindowGuard();   // 去重：同一时刻只保留最新一轮守护
		if (owner == null || restoreTo == WindowState.Minimized) {
			return;   // 无宿主窗口 / 加载前本就最小化：无需守护
		}
		try {
			hostWindowRestoreState = restoreTo;
			guardedHostWindow = owner;
			owner.StateChanged += GuardedHostWindow_StateChanged;
			var ticks = 0;
			var guard = new System.Windows.Threading.DispatcherTimer {
				Interval = TimeSpan.FromMilliseconds(350)
			};
			guard.Tick += (_, _) => {
				ticks++;
				try {
					if (!ReferenceEquals(guardedHostWindow, owner)) {
						guard.Stop();
						return;
					}
					if (owner.WindowState == WindowState.Minimized) {
						RestoreHostWindow(owner);
						return;
					}
				} catch (Exception e) {
					App.Log("[Preview] 恢复宿主窗口异常: " + e.Message);
				}
				if (ticks >= 10) {   // 约 3.5 秒后停止监测
					StopHostWindowGuard();
				}
			};
			hostWindowGuardTimer = guard;
			guard.Start();
		} catch (Exception e) {
			StopHostWindowGuard();
			App.Log("[Preview] 守护宿主窗口异常: " + e.Message);
		}
	}

	/// <summary>
	/// v1.4.7（F-022）：宿主窗口被最小化时区分来源 ——
	/// 仅当"300ms 内有真实键鼠输入 且 光标不在窗口内容区"（点最小化按钮/任务栏/窗口外）时
	/// 视为用户主动最小化，停止守护；其余交给定时器按"预览器误最小化"恢复。
	/// 叠加"光标在内容区内即不视为用户最小化"的原因：用户刚点选文件（输入仍在 300ms 内）
	/// 随后预览器立即把窗口最小化时，不能把这次"选文件的点击"误判成最小化操作。
	/// </summary>
	private void GuardedHostWindow_StateChanged(object? sender, EventArgs e) {
		if (sender is not Window window || !ReferenceEquals(window, guardedHostWindow)) {
			return;
		}
		if (restoringHostWindow || window.WindowState != WindowState.Minimized) {
			return;
		}
		if (IsRecentUserInput(300) && !IsCursorInsideWindowContent(window)) {
			App.Log("[Preview] 检测到用户主动最小化宿主窗口，停止守护");
			StopHostWindowGuard();
		}
	}

	/// <summary>v1.4.7（F-022）：光标当前是否位于窗口客户区内（最小化按钮在非客户区/标题栏）</summary>
	private static bool IsCursorInsideWindowContent(Window window) {
		try {
			var p = System.Windows.Input.Mouse.GetPosition(window);
			return p.X >= 0 && p.Y >= 0 && p.X <= window.ActualWidth && p.Y <= window.ActualHeight;
		} catch {
			return false;
		}
	}

	/// <summary>v1.4.7（F-022）：恢复被预览器意外最小化的宿主窗口</summary>
	private void RestoreHostWindow(Window owner) {
		var restoreTo = hostWindowRestoreState;
		StopHostWindowGuard();
		try {
			restoringHostWindow = true;
			App.Log("[Preview] 检测到宿主窗口被预览器意外最小化，恢复为 " + restoreTo);
			owner.WindowState = restoreTo;
			owner.Activate();
		} catch (Exception e) {
			App.Log("[Preview] 恢复宿主窗口异常: " + e.Message);
		} finally {
			restoringHostWindow = false;
		}
	}

	/// <summary>v1.4.7（F-022）：距最近一次系统级键鼠输入是否在给定毫秒内</summary>
	private static bool IsRecentUserInput(uint windowMs) {
		try {
			var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
			if (!GetLastInputInfo(ref info)) {
				return false;
			}
			return unchecked((uint)Environment.TickCount - info.dwTime) <= windowMs;
		} catch {
			return false;
		}
	}

	#region Win32

	private const int WS_CHILD = 0x40000000;
	private const int WS_VISIBLE = 0x10000000;
	private const int WS_CLIPCHILDREN = 0x02000000;
	private const int WS_CLIPSIBLINGS = 0x04000000;

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern IntPtr CreateWindowEx(
		int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
		int x, int y, int nWidth, int nHeight,
		IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool DestroyWindow(IntPtr hwnd);

	// v1.2.18：解挂外部进程子窗口用（见 DetachForeignChildren）
	private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

	// v1.4.7（F-022）：区分"用户主动最小化"与"预览器误最小化"用（见 GuardedHostWindow_StateChanged）
	[StructLayout(LayoutKind.Sequential)]
	private struct LASTINPUTINFO {
		public uint cbSize;
		public uint dwTime;
	}

	[DllImport("user32.dll")]
	private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

	/// <summary>
	/// 窗口过程委托的静态引用。
	/// 必须持有引用：若只把方法组转换成委托传给 RegisterClassEx，委托可能被 GC 回收，
	/// 届时窗口类里保存的函数指针失效，系统调用它会直接崩溃。
	/// </summary>
	private static readonly WindowProcDelegate WindowProc = DefWindowProc;

	/// <summary>
	/// 注册承载预览的窗口类（窗口过程交给系统默认处理即可）
	/// </summary>
	static FilePreviewHost() {
		try {
			var wc = new WNDCLASSEX {
				cbSize = Marshal.SizeOf<WNDCLASSEX>(),
				style = 0,
				lpfnWndProc = WindowProc,
				cbClsExtra = 0,
				cbWndExtra = 0,
				hInstance = GetModuleHandle(null),
				hIcon = IntPtr.Zero,
				hCursor = IntPtr.Zero,
				hbrBackground = (IntPtr)6,  // v1.2.16 引入 / v1.2.19 修正：COLOR_WINDOW(5) + 1 = 6 ——
				                            // 按 Win32 约定，系统色作背景必须传"颜色索引 + 1"；
				                            // 原字面值 5 会被系统视为无效画刷（擦除兜底实际未生效）。
				                            // 该项是"预览错位"的兜底防线：宿主窗口无内容时以系统窗口色
				                            // 擦除，避免暴露其下未被 WPF 重绘的陈旧像素
				lpszMenuName = null,
				lpszClassName = WindowClassName,
				hIconSm = IntPtr.Zero
			};
			RegisterClassEx(ref wc);
		} catch (Exception e) {
			// 注册失败不抛出：后续 CreateWindowEx 会失败并被记录，不影响程序其余功能
			Debug.WriteLine("[Preview] 注册窗口类失败: " + e.Message);
		}
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct WNDCLASSEX {
		public int cbSize;
		public int style;
		public WindowProcDelegate lpfnWndProc;
		public int cbClsExtra;
		public int cbWndExtra;
		public IntPtr hInstance;
		public IntPtr hIcon;
		public IntPtr hCursor;
		public IntPtr hbrBackground;
		public string? lpszMenuName;
		public string lpszClassName;
		public IntPtr hIconSm;
	}

	private delegate IntPtr WindowProcDelegate(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr DefWindowProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr GetModuleHandle(string? lpModuleName);

	#endregion
}
