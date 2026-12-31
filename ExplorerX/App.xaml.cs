using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ExplorerX.Database;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Services;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using ExplorerX.Views;
using static ExplorerX.Win32.Win32Interop;

namespace ExplorerX;

public partial class App {
	public static Arguments Args { get; private set; } = null!;
	public static int ProcessorCount { get; private set; }

	/// <summary>
	/// v0.1（Win11 外观）：全局 UI 字体栈——西文走 Win11 默认界面字体 Segoe UI Variable Text，
	/// 中文回退 Microsoft YaHei UI，Win10（无 Segoe UI Variable）再回退 Segoe UI。
	/// 列表名称列自动适配的测量（FileListView.NameColumnTypeface）也用同一字体，保证量宽与实际渲染一致。
	/// </summary>
	public static FontFamily UiFontFamily { get; } = new("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");

	/// <summary>
	/// v0.1（Win11 外观）：把 TextBlock 的默认字体元数据替换为 <see cref="UiFontFamily"/>。
	/// 必须在创建任何 UI 元素之前调用（App 构造函数，早于 InitializeComponent 与所有窗口）；失败仅记录日志（纯外观差异）。
	/// 说明：Control 的默认字体元数据已由 WPF 注册（OverrideMetadata 会抛"已注册类型 Control"），
	/// 因此 Control 系走继承——窗口在构造时设 FontFamily（MainWindow / ExtractZipWindow），
	/// 菜单/工具提示由 App.xaml 的隐式样式（ContextMenu/ToolTip/MenuItem）兜底。
	/// </summary>
	private static void ApplyWin11FontDefaults() {
		try {
			TextBlock.FontFamilyProperty.OverrideMetadata(typeof(TextBlock), new FrameworkPropertyMetadata(UiFontFamily));
		} catch (Exception ex) {
			Log("[Theme] 应用 Win11 默认字体失败（沿用系统默认字体）: " + ex.Message);
		}
	}

	private App() {
		ApplyWin11FontDefaults();
	}

	private static bool isRunning;
	private static Mutex? mutex;
	private static NotifyIconWindow? notifyIconWindow;
	private static NotifyMemoryMappedFile? notifyMmf;

	/// <summary>
	/// 次要实例（多开）：不持有 IPC 通道，因此不会接收已运行实例转发过来的打开请求，
	/// 仅用于同时运行不同版本进行对比验证。
	/// </summary>
	public static bool IsSecondaryInstance { get; private set; }

	/// <summary>
	/// 日志文件大小上限（字节）。超过后轮转为 app.old.log，避免长期运行把日志撑到几百 MB
	/// </summary>
	private const long LogMaxBytes = 1024 * 1024;

	/// <summary>
	/// IPC 缓冲区字节数。
	/// v1.2.9：1024 → 65536（B4B-11）——"Open|路径1|路径2…" 载荷随路径数量/长度增长，
	/// 旧容量连一个长路径都装不下；发送端超容量时 Write 抛出的异常此前被静默吞掉。
	/// 两侧（主实例 createNew=true、次实例 createNew=false）必须使用同一容量
	/// </summary>
	private const long IpcCapacityBytes = 64 * 1024;

	// ─── v1.4.7（PF-035）：异步批量日志 ────────────────────────────────────────────
	// 原实现每行日志在全局锁内：Directory.CreateDirectory + File.Exists + new FileInfo().Length +
	// File.AppendAllText = 5–6 次系统调用；UI 热路径（预览/列宽/切标签）每次 0.3–2ms（慢盘 2–10ms），
	// 且后台线程持锁写盘时 UI 线程的 Log 一起被卡。现改为：
	//   · Log() 只入队（无锁 ConcurrentQueue）+ 唤醒写线程，零磁盘 IO；
	//   · 单个后台写线程批量落盘（一次 write 合并多行）；
	//   · 部署目录 / 日志路径只解析一次（静态缓存）；
	//   · 轮转按写线程维护的累计字节判定（不再每行 stat）；
	//   · 队列上限 1 万条：满了丢最旧（保持最近日志，内存有界）；
	//   · 退出时 OnExit → FlushLog() 排空队列后写线程结束（后台线程不阻止进程退出）。
	private static readonly ConcurrentQueue<string> LogQueue = new();
	private static readonly SemaphoreSlim LogSignal = new(0);
	private static readonly ManualResetEventSlim LogWriterExited = new(false);
	/// <summary>队列上限（条）：极端洪泛（循环打日志）时丢最旧，避免内存无限增长</summary>
	private const int LogQueueCapacity = 10000;
	/// <summary>入队但尚未被写线程取走的条目数（队列上限判据）</summary>
	private static int logPendingCount;
	/// <summary>因队满被丢弃的条数（写线程落盘时补一条汇总日志）</summary>
	private static long logDroppedCount;
	/// <summary>写线程启动标志（0=未启动，1=已启动；Interlocked 保证只启动一次）</summary>
	private static int logWriterStarted;
	/// <summary>写线程退出请求（OnExit 的 FlushLog 置位）</summary>
	private static volatile bool logStopRequested;
	/// <summary>写线程独占：当前 app.log 的已知字节数（-1=尚未从磁盘读取）</summary>
	private static long logFileBytes = -1;
	private static string? logDirectoryCache;
	private static string? logFilePathCache;
	private static string? logOldFilePathCache;

	/// <summary>
	/// 记录一条日志到部署目录 Data/app.log（v1.4.7 PF-035 起为异步入队，由后台写线程批量落盘）。
	/// 用于记录未处理异常、启动期故障与关键诊断信息（日志失败不影响主流程）。
	/// </summary>
	internal static void Log(string message) {
		try {
			var line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine;
			EnsureLogWriterStarted();
			LogQueue.Enqueue(line);
			var pending = Interlocked.Increment(ref logPendingCount);
			// 队列上限：超限丢最旧（写线程消费不及/极端洪泛时保持内存有界）
			while (pending > LogQueueCapacity && LogQueue.TryDequeue(out _)) {
				pending = Interlocked.Decrement(ref logPendingCount);
				Interlocked.Increment(ref logDroppedCount);
			}
			LogSignal.Release();
		} catch {
			// 诊断日志失败不影响主流程
		}
	}

	private static void EnsureLogWriterStarted() {
		if (Interlocked.CompareExchange(ref logWriterStarted, 1, 0) != 0) {
			return;
		}
		var thread = new Thread(LogWriterWork) {
			IsBackground = true,
			Name = "ExplorerXLogWriter"
		};
		thread.Start();
	}

	/// <summary>
	/// 日志写线程主体（唯一写盘者）：被信号唤醒（或 250ms 兜底超时）后排空队列批量落盘。
	/// 任何异常都在循环内消化——写线程一旦退出，后续日志会全部积压。
	/// </summary>
	private static void LogWriterWork() {
		var batch = new StringBuilder(16 * 1024);
		while (true) {
			try {
				if (logStopRequested) {
					DrainLogQueue(batch);   // 退出：排空剩余日志
					break;
				}
				LogSignal.Wait(250);
				DrainLogQueue(batch);
				// 清掉多余的唤醒计数：一次 drain 已消费全部队列，残留计数只会让循环空转 N 次
				// （若恰有日志在 drain 之后入队，其 250ms 兜底超时仍会把它写掉）
				while (LogSignal.Wait(0)) { }
			} catch {
				// 磁盘满/文件被占用等：忽略本次，继续下一轮
			}
		}
		LogWriterExited.Set();
	}

	/// <summary>把队列里已积累的日志合并成一次写盘</summary>
	private static void DrainLogQueue(StringBuilder batch) {
		batch.Clear();
		var count = 0;
		while (LogQueue.TryDequeue(out var line)) {
			Interlocked.Decrement(ref logPendingCount);
			batch.Append(line);
			count++;
		}
		if (count == 0) {
			return;
		}
		var dropped = Interlocked.Exchange(ref logDroppedCount, 0);
		if (dropped > 0) {
			batch.Insert(0, DateTime.Now.ToString("HH:mm:ss.fff") + " [Log] 日志队列已满，丢弃最旧 " + dropped + " 条" + Environment.NewLine);
		}
		WriteLogBatch(batch.ToString());
	}

	/// <summary>
	/// 批量写盘（写线程独占）：路径只解析一次；轮转按累计字节判定；一次 write 写入整批。
	/// </summary>
	private static void WriteLogBatch(string text) {
		if (string.IsNullOrEmpty(text)) {
			return;
		}
		try {
			if (logFilePathCache == null) {
				var baseDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
				logDirectoryCache = Path.Combine(baseDirectory, "Data");
				logFilePathCache = Path.Combine(logDirectoryCache, "app.log");
				logOldFilePathCache = Path.Combine(logDirectoryCache, "app.old.log");
			}
			Directory.CreateDirectory(logDirectoryCache!);
			if (logFileBytes < 0) {
				try {
					logFileBytes = File.Exists(logFilePathCache) ? new FileInfo(logFilePathCache!).Length : 0;
				} catch {
					logFileBytes = 0;
				}
			}
			var bytes = Encoding.UTF8.GetByteCount(text);
			// 超过上限先轮转（只保留一代）：否则运行数周后日志可达数百 MB
			if (logFileBytes > 0 && logFileBytes + bytes > LogMaxBytes) {
				try {
					File.Copy(logFilePathCache!, logOldFilePathCache!, true);
					File.WriteAllText(logFilePathCache!, string.Empty);
					logFileBytes = 0;
				} catch {
					// 轮转失败（文件被占用等）：继续追加，不影响日志功能
				}
			}
			// append:true 的 StreamWriter 行为与原 File.AppendAllText 一致
			// （新文件/空文件写 UTF-8 BOM，追加到已有内容不重复写 BOM）
			using (var writer = new StreamWriter(logFilePathCache!, append: true, Encoding.UTF8)) {
				writer.Write(text);
			}
			logFileBytes += bytes;
		} catch {
			// 诊断日志失败不影响主流程
		}
	}

	/// <summary>
	/// v1.4.7（PF-035）：退出前同步刷新日志队列（OnExit 调用）。
	/// 置位停止请求并唤醒写线程；等待其排空队列并结束（最多 2 秒，避免磁盘异常时卡住退出）。
	/// </summary>
	internal static void FlushLog() {
		try {
			if (Volatile.Read(ref logWriterStarted) == 0) {
				return;   // 从未写过日志：无需刷新
			}
			logStopRequested = true;
			LogSignal.Release();
			LogWriterExited.Wait(2000);
		} catch {
			// 退出阶段不再抛异常
		}
	}

	/// <summary>
	/// v1.2.21（L1）：订阅"显示过滤类"设置项（见 <see cref="Settings.CommonSettings.RefreshRequiredKeys"/>）
	/// 的变更事件。事件在 UI 线程触发（设置面板绑定写回路径），回调内直接刷新即可。
	/// SettingsItem.Changed 的调用侧已做异常隔离（InvokeChangedSafely），此处仍自行兜底。
	/// </summary>
	private static void SubscribeDisplayFilterChanges() {
		foreach (var key in Settings.CommonSettings.RefreshRequiredKeys) {
			Settings.Current[key].Changed += _ => RefreshAllOpenFolders();
		}
	}

	/// <summary>
	/// v1.2.21（L1）：显示过滤类设置变更后，刷新所有窗口、所有分屏、所有标签页的当前目录，
	/// 使"显示隐藏文件/显示系统文件"等设置**立即生效**（原实现只在下一次枚举时生效）。
	/// 跳过：休眠标签（无内容，唤醒时自会重新加载）、主页与搜索结果（非文件系统枚举，设置不影响其内容）。
	/// 整段隔离异常：单个标签刷新失败（目录已失效等）不能中断其余标签的刷新。
	/// </summary>
	private static void RefreshAllOpenFolders() => RefreshOpenFoldersExcept(null);

	/// <summary>
	/// v1.2.21（L1）／v1.2.22（L2 复用）：刷新所有窗口、所有分屏、所有标签页的当前目录，
	/// 跳过 <paramref name="except"/> 指定的标签（供 C4「应用到所有文件夹」复用：
	/// 来源标签自身即目标视图，无需刷新；其余已打开目录需立即套用新全局默认）。
	/// 跳过：休眠标签（无内容，唤醒时自会重新加载）、主页与搜索结果（非文件系统枚举）。
	/// 整段隔离异常：单个标签刷新失败（目录已失效等）不能中断其余标签的刷新。
	/// </summary>
	internal static void RefreshOpenFoldersExcept(ViewModels.FileTabViewModel? except) {
		var refreshed = 0;
		try {
			// 注意：须全限定 Views.MainWindow —— 在 App（继承 Application）的上下文里，
			// 裸写 MainWindow 会被解析为 Application.MainWindow 实例属性，而非 ExplorerX.Views.MainWindow 类
			foreach (var window in Views.MainWindow.AllWindows) {
				foreach (var tabControl in window.SplitGrid) {
					foreach (var tab in tabControl.TabItems) {
						if (tab.IsSleeping || tab.PathType is Models.PathType.Home or Models.PathType.Search) {
							continue;
						}
						if (except != null && ReferenceEquals(tab, except)) {
							continue;   // 来源标签即目标视图，无需刷新
						}
						try {
							tab.Refresh();
							refreshed++;
						} catch (Exception e) {
							Log("[Settings] 刷新单个标签失败（" + tab.FullPath + "）: " + e.Message);
						}
					}
				}
			}
			Log("[Settings] 已刷新 " + refreshed + " 个打开目录" + (except != null ? "（跳过来源标签）" : ""));
		} catch (Exception e) {
			Log("[Settings] 刷新打开目录失败: " + e.Message);
		}
	}

	/// <summary>
	/// 判断本进程是否应作为"独立实例"启动（而不是把参数转发给已运行实例后退出）。
	/// 规则：
	///   已存在**同版本**实例 → 返回 false（同版本始终保持单实例：转发参数并退出）；
	///   只存在**不同版本**实例 → 返回 true（升级后直接双击新版即可启动，不必先手动退出旧版）。
	/// 说明：两个条件必须同时判断——只看"是否有不同版本"会导致：只要有一个旧版在运行，
	/// 同版本就能无限重复启动，破坏单实例语义。
	/// 另外注意不能使用 Process.GetProcessesByName("ExplorerX")：版本化可执行文件
	/// （如 ExplorerX_v0.7.35.exe）的进程名带版本后缀，精确匹配会漏掉所有其它版本，
	/// 导致误判"没有其它版本在运行"（历史上表现为：双击新版却打开了旧版）。
	/// 另：整个检测放到独立线程执行——枚举进程、读取文件版本会调用 Win32 API 并设置
	/// 本线程的 last error，若与后续依赖 GetLastWin32Error 的启动代码在同一线程，
	/// 可能造成误判（历史上曾导致托盘图标创建时误抛异常）。独立线程可彻底隔离该副作用。
	/// </summary>
	private static async Task<bool> ShouldStartAsSeparateInstanceAsync() {
		// 枚举进程、读取文件版本全部是系统调用，极端情况下（某进程主模块不可读、
		// 系统繁忙）可能长时间阻塞；给整段检测设上限，超时按"同版本"处理以保持单实例语义，
		// 避免程序启动卡死在这一步（用户看到的是"双击没反应"）
		const int DetectionTimeoutMs = 3000;
		try {
			var task = Task.Run(() => {
				try {
					// v1.4.7（PF-018）：版本查询按路径缓存——同一路径（含本进程）只读一次版本资源
					var versionCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
					string? GetFileVersion(string filePath) {
						if (!versionCache.TryGetValue(filePath, out var version)) {
							version = FileVersionInfo.GetVersionInfo(filePath).FileVersion;
							versionCache[filePath] = version;
						}
						return version;
					}
					// 注意：必须用"可执行文件(EXE)路径"来排除自身进程。
					// Assembly.Location 返回的是 DLL 路径（本程序为多文件发布），
					// 与 Process.MainModule.FileName（EXE 路径）永不相等，会导致自身进程
					// 被误判为"同版本实例在运行"，进而拒绝多开（表现为：新版无法启动）。
					var currentPath = Environment.ProcessPath
						?? Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, ".exe");
					var currentVersion = GetFileVersion(currentPath);
					// 排除自身只能按进程 ID：同版本的多个实例路径完全相同，
					// 若按路径排除会把它当成"自身"忽略掉，导致同版本单实例失效（可无限重复启动）
					var currentProcessId = Environment.ProcessId;
					var sameVersionRunning = false;
					var differentVersionRunning = false;
					var seen = 0;
					// Process 对象持有原生句柄，必须显式释放；不能直接 foreach(Process.GetProcesses())——
					// 循环内的 continue 会跳过释放，造成句柄泄漏（每次启动泄漏一批）
					var processes = Process.GetProcesses();
					try {
						foreach (var p in processes) {
							try {
								// 同时匹配 ExplorerX（本版）与 ExplorerEx（更名前的旧版）：
								// 更名后仍需识别旧进程，否则启动新版时发现不了正在运行的旧版，
								// 会把打开请求转发给旧版、然后自己退出（用户看到的是旧版窗口）。
								if (!p.ProcessName.StartsWith("ExplorerX", StringComparison.OrdinalIgnoreCase) &&
								    !p.ProcessName.StartsWith("ExplorerEx", StringComparison.OrdinalIgnoreCase)) {
									continue;
								}
								if (p.Id == currentProcessId) {
									continue;  // 自身进程
								}
								var path = p.MainModule?.FileName;
								if (path == null) {
									continue;
								}
								seen++;
								var otherVersion = GetFileVersion(path);
								Log("[MultiInstance] 发现其它实例 PID=" + p.Id + " 版本=" + otherVersion + " 路径=" + path);
								if (string.Equals(otherVersion, currentVersion, StringComparison.OrdinalIgnoreCase)) {
									sameVersionRunning = true;   // 同版本在运行 → 必须保持单实例
								} else {
									differentVersionRunning = true;
								}
							} catch (Exception ex) {
								Log("[MultiInstance] 读取进程 PID=" + p.Id + " 失败: " + ex.Message);
							}
						}
					} finally {
						foreach (var p in processes) {
							try {
								p.Dispose();
							} catch {
								// 已退出进程的句柄释放失败可忽略
							}
						}
					}
					var result = differentVersionRunning && !sameVersionRunning;
					Log("[MultiInstance] 本版本=" + currentVersion + " 其它实例=" + seen + " 同版本=" + sameVersionRunning + " 不同版本=" + differentVersionRunning + " → 独立启动=" + result);
					return result;
				} catch (Exception ex) {
					// 检测失败按"同版本"处理，保持原有单实例行为
					Log("[MultiInstance] 检测异常，按单实例处理: " + ex.Message);
					return false;
				}
			});
			// v1.4.7（PF-018）：改 await 等待（WhenAny + Delay 超时）——原 task.Wait(3000) 在 UI 线程
			// 同步阻塞（实测该段 84ms）；await 期间 UI 线程保持响应，超时语义不变
			var finished = await Task.WhenAny(task, Task.Delay(DetectionTimeoutMs));
			if (finished != task) {
				Log("[MultiInstance] 检测超时（>" + DetectionTimeoutMs + "ms），按单实例处理");
				return false;
			}
			return await task;
		} catch (Exception ex) {
			Log("[MultiInstance] 调度异常: " + ex.Message);
			return false;
		}
	}

	protected override async void OnStartup(StartupEventArgs e) {
		// 全局兜底：启动期任一环节失败（容器注册、设置解析、数据库初始化、主题资源缺失等）
		// 都必须留下可诊断的日志并提示用户，而不是"静默闪退"。
		// 原实现主体无 try/catch，异常会冒泡到 DispatcherUnhandledException（Handled=false）直接终止进程。
		try {
			await RunStartupAsync(e);
		} catch (Exception ex) {
			Log("[FatalStartup] 启动失败: " + ex);
			TryReportStartupFailure(ex);
		}
	}

	/// <summary>
	/// 启动流程主体（由 <see cref="OnStartup"/> 统一兜底异常）
	/// </summary>
	private async Task RunStartupAsync(StartupEventArgs e) {
		// 启动各阶段耗时打点（Release 亦写入 app.log）：
		// 用户反馈冷启动偶发 ~10 秒卡顿，但原耗时统计全在 #if DEBUG 里，Release 无从诊断。
		// 打点本身零成本（Stopwatch + 几次日志追加），卡顿时日志可直接指认慢在哪一段
		var sw = Stopwatch.StartNew();
		long lastMark = 0;
		void Mark(string stage) {
			var now = sw.ElapsedMilliseconds;
			Log("[Startup] " + stage + " +" + (now - lastMark) + "ms（累计 " + now + "ms）");
			lastMark = now;
		}
		// 首个列表渲染完成（NameColumn 首次适配）时的累计耗时后缀：startupMarkSource 置位后只消费一次，
		// 之后的 NameColumn 适配（导航/列宽变化）不再附带，保持日志干净
		startupStopwatch = sw;
		Mark("进入启动流程");
		// v1.4.7（PF-041）：删除内层重复的 try/catch（与 OnStartup 外层完全同文）——
		// 内层全捕且不重抛、Log 自身永不抛 → 外层 catch 不可达；保留 OnStartup 外层统一兜底即可
		await RunStartupAsync(e, Mark);
	}

	private static Stopwatch? startupStopwatch;
	private static volatile bool startupFirstListRendered;

	/// <summary>
	/// 启动期首个列表渲染完成时返回"（首屏列表渲染累计 Xms）"后缀并关闭打点；
	/// 非启动期（已消费或计时器不可用）返回空串。供 NameColumn 首次适配日志调用
	/// </summary>
	public static string ConsumeStartupMarkSuffix() {
		if (startupFirstListRendered || startupStopwatch == null) {
			return string.Empty;
		}
		startupFirstListRendered = true;
		return "（首屏列表渲染累计 " + startupStopwatch.ElapsedMilliseconds + "ms）";
	}

	/// <summary>
	/// 启动流程实现（由 <see cref="RunStartupAsync"/> 统一兜底异常与打点）
	/// </summary>
	private async Task RunStartupAsync(StartupEventArgs e, Action<string> mark) {
		// 全局未处理异常日志（长期策略，非临时诊断）：
		// Dispatcher 异常记录后 Handled=false —— 即按 WPF 默认语义终止进程，这是有意保留的行为
		// （崩溃后终止，避免留下半死状态；与 OnStartup 的启动兜底不同，此处不做恢复）。
		// 三个钩子的价值在于：进程以非正常路径退出时，app.log 里能查到具体异常，而不是"静默闪退"
		// v1.4.7（PF-035）：异步日志下，未处理异常属进程终止路径（Handled=false / AppDomain 崩溃）——
		// 记录后立即同步 FlushLog，否则最后一条崩溃日志可能还留在队列里来不及落盘
		AppDomain.CurrentDomain.UnhandledException += (_, ex) => {
			Log("AppDomain: " + ex.ExceptionObject);
			FlushLog();
		};
		DispatcherUnhandledException += (_, ex) => {
			Log("Dispatcher: " + ex.Exception);
			FlushLog();
			ex.Handled = false;
		};
		TaskScheduler.UnobservedTaskException += (_, ex) => Log("Task: " + ex.Exception);

		Service.AddSingleton<ILoggerService, DefaultLogger>();
		Service.AddSingleton<IConfigureService, RegistryConfigure>();
		Service.Build();
		mark("服务容器构建完成");

		// 统一界面语言为简体中文。
		// 原先这行散落在 NotifyIconWindow 的构造函数里，而该窗口是在 MainWindow 之后创建的 ——
		// 于是主窗口已用系统默认语言解析完资源，之后创建的窗口才用中文，
		// 同一进程内出现语言混用。改到"创建任何 UI 之前"执行。
		// DefaultThreadCurrentUICulture 一并设置：后台线程里的 .L() 本地化调用同样需要中文
		try {
			var chinese = new CultureInfo("zh-CN");
			Thread.CurrentThread.CurrentUICulture = chinese;
			CultureInfo.DefaultThreadCurrentUICulture = chinese;
		} catch {
			// 语言设置失败不影响启动（最坏情况是显示系统默认语言）
		}

		AttachConsole(-1);
		_ = Console.Out.FlushAsync();  // 控制台输出无需等待，避免首屏前阻塞
		try {
			Args = new Arguments(e.Args);
		} catch (ArgumentException ae) {
			Console.WriteLine("UnknownArgument".L() + ae.Message);
			Current.Shutdown();
			return;
		}
		if (Args.ShowHelp) {
			Console.WriteLine("#AppHelp".L());
			Current.Shutdown();
			return;
		}
		if (Args.RequireDebugger) {
			Debugger.Launch();
		}
		// v1.2.9：-b（后台启动）不创建主窗口，路径参数没有承载窗口从而被丢弃（B4B-44 关联待确认项）。
		// 原为静默丢弃；补一条日志使该组合可诊断（是否让 -b 也建隐藏窗口属产品决策，本次不改行为）
		if (Args.RunInBackground && Args.Paths.Count > 0) {
			Log("[Args] -b（后台启动）与 " + Args.Paths.Count + " 个路径参数同时给出：未创建主窗口，路径将被忽略");
		}

		// 注意：Mutex / IPC 通道名沿用旧的 "ExplorerEx*" 前缀（而非 ExplorerX）。
		// 这两个名称是历史版本之间的进程间约定：用户机器上可能仍有更名前/旧版本的
		// 进程在运行（多实例检测会枚举 ExplorerX*/ExplorerEx* 进程），改名会让新旧
		// 版本之间无法正常互认（互抢资源或重复建窗）。它们只影响进程间行为，
		// 用户不可见，不影响品牌化。
		mutex = new Mutex(true, "ExplorerExMut", out var createdNew);
		if (!createdNew) {  // 已有 ExplorerX 实例在运行
			mark("Mutex 获取（已有实例）");
			// 多开模式：显式指定（-m），或"存在不同版本实例且无同版本实例"
			// （升级后直接双击新版即可启动，便于对比验证；同版本仍保持单实例转发行为）
			var asSeparate = await ShouldStartAsSeparateInstanceAsync();
			// v1.2.10（V129-02）：日志与实际分支判断对齐——-m 显式多开时实际也走"独立实例"
			// 分支（下方判断为 `Args.MultiInstance || asSeparate`），原日志只输出 asSeparate，
			// -m=True 时会误报"将转发后退出"
			var willStartSeparate = Args.MultiInstance || asSeparate;
			Log("[MultiInstance] 已有实例运行，-m=" + Args.MultiInstance + " 应独立启动=" + willStartSeparate
				+ (willStartSeparate ? "（作为独立实例继续启动）" : "（把参数转发给已有实例后退出）"));
			mark("多实例检测完成");
			if (willStartSeparate) {
				IsSecondaryInstance = true;
				// 次要实例不创建 IPC 通道（名称已被主实例占用），下方初始化会跳过
			} else {
				try {
					notifyMmf = new NotifyMemoryMappedFile("ExplorerExIPC", IpcCapacityBytes, false);
					// Args.Paths 中才是真正的路径参数（ArgumentParser 已剔除 -h/-b 等选项），
					// 修复原先用 e.Args[1] 导致：只传一个路径时被忽略、传 "选项 路径" 时把选项当路径的问题
					var command = Args.Paths.Count > 0
						? "Open|" + string.Join("|", Args.Paths)  // 文件名不允许含 '|'，可安全用作分隔符
						: "Open";
					notifyMmf.Write(Encoding.UTF8.GetBytes(command));
					notifyMmf.Dispose();
					Current.Shutdown();   // 转发成功：本实例使命完成，退出
					return;
				} catch (Exception ex) {
					// v1.2.10（V129-01）：转发失败**降级为独立实例继续启动**，不再静默退出。
					// 背景：新旧版本共存时（如旧版仍持有 IPC 通道），旧通道容量可能小于本版
					// （v1.2.8=1024 字节 < 本版 IpcCapacityBytes=64KB），打开/写入必然抛错；
					// 原实现（含 v1.2.9 仅补日志的版本）随后无条件 Shutdown，用户看到的是
					// "双击没反应"。降级后最坏效果是多开一个窗口，功能不受损。
					Log("[IPC] 转发打开请求失败，降级为独立实例启动: " + ex.Message);
					IsSecondaryInstance = true;
					try { notifyMmf?.Dispose(); } catch { /* 清理失败不影响降级启动 */ }
					notifyMmf = null;
				}
			}
		}

#if DEBUG
		Trace.WriteLine("Start load database");
#endif
		var loadDbTask = DbMain.Initialize();

		// v1.2.20（E2-1）：数据库预热——首次查询的 SQLite 初始化固定成本（实测约 700~900ms）
		// 与主窗口构造并行执行，不再落在"首次目录加载"的关键路径上（首屏列表可用时间约 -700ms）。
		// 传入 loadDbTask 确保建表完成后再查询；预热失败仅记日志，不影响功能
		DbMain.WarmUp(loadDbTask);

		isRunning = true;
		if (!IsSecondaryInstance) {  // 次要实例跳过 IPC：通道名已被主实例占用，且无需接收已运行实例转发的打开请求
			notifyMmf = new NotifyMemoryMappedFile("ExplorerExIPC", IpcCapacityBytes, true);
			_ = Task.Factory.StartNew(IpcWork, TaskCreationOptions.LongRunning);
		}

		ProcessorCount = Environment.ProcessorCount;
		IconHelper.Initialize();
		Shell32Interop.Initialize();
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		Settings.Current.LoadSettings();
		mark("设置加载完成（含注册表）");
		// v1.2.21（L1）：订阅"显示过滤类"设置项 —— 变更后立即刷新所有已打开目录
		// （修复"改完设置当前目录无变化、需手动刷新"的功能逻辑排斥）
		SubscribeDisplayFilterChanges();
		// v1.4.7（PF-008）：主题变更改由全局唯一订阅者统一处理（全局资源 1 次 + 逐窗口 DWM/材质）——
		// 原实现由每个 MainWindow 的实例处理器调用 App.ChangeTheme → N 窗 N 次全局资源字典加载；
		// 且启动期重复调 2 次（此处 + MainWindow 构造）
		Settings.ThemeChanged += ApplyThemeToAllWindows;

		// 应用主题主色：优先用户在 设置→外观→配色 中选择的颜色，未选择时用系统强调色
		ChangeTheme(Settings.Current.AccentColorOrDefault, false);
		mark("主题应用完成");

		// 先显示窗口（首屏），再等待数据库加载，避免启动被数据库阻塞
		// v1.2.10（V129-03）：打点文案按实际分支区分——原实现无条件写"主窗口显示（首屏可见）"，
		// -b 后台模式实际未创建窗口，日志会误导启动诊断
		if (!Args.RunInBackground) {
			new MainWindow(null).Show();
			mark("主窗口显示（首屏可见）");
		} else {
			mark("后台模式（-b）：未创建主窗口");
		}

		// 托盘图标/剪贴板监听非首屏必需，延迟到窗口显示后创建，加速首屏；
		// 用 try-catch 保护：托盘/剪贴板初始化失败（如剪贴板被其它进程占用）不应导致程序整体无法启动
		// ★ 诊断开关（v1.1.8 测试用）：环境变量 EXPLORERX_NO_TRAY=1 时跳过托盘窗口
		if (Environment.GetEnvironmentVariable("EXPLORERX_NO_TRAY") == "1") {
			Log("[Diag] 已跳过 NotifyIconWindow（EXPLORERX_NO_TRAY=1）");
		} else {
			try {
				notifyIconWindow = new NotifyIconWindow();
			} catch (Exception ex) {
				Log("NotifyIconWindow init FAILED (non-fatal): " + ex);
			}
		}
		mark("托盘初始化完成");

		await loadDbTask;
		mark("数据库加载完成");

#if DEBUG
		EventManager.RegisterClassHandler(typeof(UIElement), UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, args) => {
			if (args.Key == Key.Pause) {
				Debugger.Break();
			}
		}));
#endif
	}

	/// <summary>
	/// 启动失败时的用户提示（不依赖 MainWindow，因为失败可能发生在窗口创建之前）
	/// </summary>
	private static void TryReportStartupFailure(Exception ex) {
		try {
			// 明确限定为 WPF 的 MessageBox（using static Win32Interop 也导入了同名方法）
			System.Windows.MessageBox.Show(
				"启动失败：\n" + ex.Message + "\n\n详细信息见程序目录 Data\\app.log",
				"ExplorerX",
				MessageBoxButton.OK,
				MessageBoxImage.Error);
		} catch {
			// 连提示都无法显示（如无 GUI 会话）：日志已记录，直接退出
		} finally {
			Current?.Shutdown(-1);
		}
	}

	/// <summary>
	/// 主题画刷名称清单（缓存）。
	/// 原先每次切换主题都要从 pack URI 加载 Brushes.xaml 再取 Keys（XAML 解析开销），
	/// 缓存后切换配色/明暗模式时只需遍历名称列表替换颜色值。
	/// </summary>
	private static readonly string[] ThemeBrushNames = LoadThemeBrushNames();

	private static string[] LoadThemeBrushNames() {
		var brushes = new ResourceDictionary {
			Source = new Uri("pack://application:,,,/HandyControl;component/Themes/Basic/Brushes.xaml", UriKind.Absolute)
		};
		var names = new string[brushes.Keys.Count];
		brushes.Keys.CopyTo(names, 0);
		return names;
	}

	/// <summary>
	/// v1.4.7（PF-008）：主题变更的统一订阅者（进程级唯一）：先更新全局资源（Application.Resources）一次，
	/// 再遍历所有窗口应用各自的 DWM/亚克力设置（原为每个 MainWindow 的实例处理器各自调用 App.ChangeTheme）
	/// </summary>
	private static void ApplyThemeToAllWindows() {
		ChangeTheme(Settings.Current.AccentColorOrDefault);
		foreach (var window in Views.MainWindow.AllWindows) {
			window.ApplyWindowTheme();
		}
	}

	public static void ChangeTheme(Color primaryColor, bool useAnimation = true) {
		var primaryHsvColor = primaryColor.ToHsv();
		var lightPrimaryColor = new HsvColor(primaryHsvColor.hue, primaryHsvColor.saturation * 0.8, primaryHsvColor.value).ToRgb();
		var darkPrimaryColor = new HsvColor(primaryHsvColor.hue, primaryHsvColor.saturation * 1.25, primaryHsvColor.value).ToRgb();
		var newColors = new ResourceDictionary {
			Source = new Uri(Settings.Current.IsDarkMode ? "pack://application:,,,/HandyControl;component/Themes/Basic/Colors/ColorsDark.xaml" : "pack://application:,,,/HandyControl;component/Themes/Basic/Colors/Colors.xaml", UriKind.Absolute),
			["LightPrimaryColor"] = lightPrimaryColor,
			["PrimaryColor"] = primaryColor,
			["DarkPrimaryColor"] = darkPrimaryColor,
			["LightSelectColor"] = Color.FromArgb(0x66, lightPrimaryColor.R, lightPrimaryColor.G, lightPrimaryColor.B),
			["SelectColor"] = Color.FromArgb(0x99, primaryColor.R, primaryColor.G, primaryColor.B),
			["DarkSelectColor"] = Color.FromArgb(0xCC, darkPrimaryColor.R, darkPrimaryColor.G, darkPrimaryColor.B),
			["TitleColor"] = primaryColor,
			["SecondaryTitleColor"] = lightPrimaryColor
		};
		// v0.2（现代科技感 · 强调色系统）：强调色衍生色——12% 选中/淡底、7% 悬停底、50% 强调边，
		// 以及按强调色亮度自动选择的高对比前景（浅色强调 → 深字；深色强调 → 白字）。
		// 这三个半透明色与前景色由 Brushes.xaml 中新增的 AccentSoft/Faint/Edge/Foreground 画刷引用，
		// 保证用户在 设置→外观→配色 切换任意强调色时，全部 accent 视觉元素同步变化。
		newColors["AccentSoftColor"] = Color.FromArgb(0x1F, primaryColor.R, primaryColor.G, primaryColor.B);
		newColors["AccentFaintColor"] = Color.FromArgb(0x12, primaryColor.R, primaryColor.G, primaryColor.B);
		newColors["AccentEdgeColor"] = Color.FromArgb(0x80, primaryColor.R, primaryColor.G, primaryColor.B);
		var accentLuminance = (0.2126 * primaryColor.R + 0.7152 * primaryColor.G + 0.0722 * primaryColor.B) / 255.0;
		newColors["AccentForegroundColor"] = accentLuminance > 0.55 ? Color.FromRgb(0x0E, 0x13, 0x19) : Colors.White;
		// 用户在 设置→外观→配色 中选择了具体颜色时：把界面背景/面板也染上该色调，
		// 使整个主题呈现所选配色的调性（而不仅是强调色变一下）
		if (Settings.Current.SelectedAccentColor is { } selectedAccent) {
			ApplyAccentTintedColors(newColors, selectedAccent, Settings.Current.IsDarkMode);
		}
		// v0.3（ClearType 恢复）：原实现在非"纯色"背板模式（默认 Acrylic / Mica）下把 WindowBackgroundColor
		// 置为全透明（Color.FromArgb(0,127,127,127)），以便窗口透出 DWM 亚克力/云母材质。
		// 但透明窗口底会让 WPF 判定文字所在渲染目标"可能透明"→ 整个窗口静默关闭 ClearType（文字退化为灰度抗锯齿）。
		// 现改为：任何背板模式都保持 WindowBackgroundColor 不透明（内容区为实色）。
		// 代价：亚克力/云母的透光效果在内容区不再可见（DWM 材质调用保留，仅被不透明内容遮挡）。
		var resources = Current.Resources;
		foreach (var brushName in ThemeBrushNames) {
			if (resources[brushName] is SolidColorBrush sc) {
				var newColor = (Color)newColors[brushName[..^5] + "Color"];
				if (sc.Color == newColor) {
					continue;
				}
				if (sc.IsFrozen) {
					sc = sc.Clone();
					if (useAnimation) {
						sc.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(newColor, new Duration(TimeSpan.FromMilliseconds(300))));
					} else {
						sc.SetValue(SolidColorBrush.ColorProperty, newColor);
					}
					resources[brushName] = sc;
				} else {
					if (useAnimation) {
						sc.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(newColor, new Duration(TimeSpan.FromMilliseconds(300))));
					} else {
						sc.SetValue(SolidColorBrush.ColorProperty, newColor);
					}
				}
			}
		}
	}

	/// <summary>
	/// 按所选配色生成"染色"用的 RGB（保留色相，套用给定的饱和度与明度）。
	/// 供亚克力窗口底色等场景复用（需要的是不带 alpha 的纯色调）。
	/// </summary>
	public static (byte r, byte g, byte b) GetAccentTintColor(Color accent, bool isDark, double brightness) {
		var hue = accent.ToHsv().hue;
		var c = new HsvColor(hue, isDark ? 0.32 : 0.10, brightness).ToRgb();
		return (c.R, c.G, c.B);
	}

	/// <summary>
	/// 根据所选配色生成"染色"的背景色系，使整个界面呈现该配色的色调（而不仅是强调色）。
	/// 做法：保留所选颜色的色相，按深色/浅色模式套用固定的饱和度与明度层次，
	/// 保证各配色之间仅有色调差异、观感一致，且正文文字保持可读。
	/// v0.3（ClearType 恢复）：各表面色（Background/Region/SecondaryRegion/ThirdlyRegion/Default/DarkDefault）
	/// 的 alpha 由原 0x66/0xCC/0xAA/0x88/0x99/0xAA 统一改为 0xFF（不透明），色相/饱和度/明度取值不变；
	/// 边框色（Border/SecondaryBorder）仍保留 0x55 半透明（仅为描边，不承载文字）。
	/// 透明表面会让 WPF 关闭 ClearType，故必须不透明。
	/// </summary>
	private static void ApplyAccentTintedColors(ResourceDictionary newColors, Color accent, bool isDark) {
		var hue = accent.ToHsv().hue;

		// 染色工具：固定色相，按给定饱和度、明度与透明度生成颜色
		Color Tint(double saturation, double value, byte alpha = 0xFF) {
			var c = new HsvColor(hue, saturation, value).ToRgb();
			return Color.FromArgb(alpha, c.R, c.G, c.B);
		}

		if (isDark) {
			// 深色模式：低明度 → 深色调（如深绿、深蓝），面板略亮以保持层次
			const double sat = 0.32;
			newColors["WindowBackgroundColor"] = Tint(sat, 0.06);           // 窗口底色（不透明）
			newColors["BackgroundColor"] = Tint(sat, 0.07, 0xFF);           // v0.3：0x66 → 0xFF
			newColors["RegionColor"] = Tint(sat, 0.17, 0xFF);               // 面板 / 卡片（v0.3：0x88 → 0xFF）
			newColors["SecondaryRegionColor"] = Tint(sat, 0.06, 0xFF);      // 次级面板（v0.3：0xAA → 0xFF）
			newColors["ThirdlyRegionColor"] = Tint(sat, 0.08, 0xFF);        // 三级面板（v0.3：0xCC → 0xFF）
			newColors["DefaultColor"] = Tint(sat, 0.07, 0xFF);              // v0.3：0x99 → 0xFF
			newColors["DarkDefaultColor"] = Tint(sat, 0.07, 0xFF);          // v0.3：0xAA → 0xFF
			newColors["BorderColor"] = Tint(sat, 0.38, 0x55);               // 描边：保留半透明
			newColors["SecondaryBorderColor"] = Tint(sat, 0.48, 0x55);
		} else {
			// 浅色模式：高明度 → 淡色调（如浅绿、浅蓝）
			const double sat = 0.10;
			newColors["WindowBackgroundColor"] = Tint(sat, 0.99);
			newColors["BackgroundColor"] = Tint(sat, 0.99, 0xFF);           // v0.3：0x66 → 0xFF
			newColors["RegionColor"] = Tint(sat, 0.99, 0xFF);               // v0.3：0xCC → 0xFF
			newColors["SecondaryRegionColor"] = Tint(sat, 0.91, 0xFF);      // v0.3：0xAA → 0xFF
			newColors["ThirdlyRegionColor"] = Tint(sat, 0.99, 0xFF);        // v0.3：0x88 → 0xFF
			newColors["DefaultColor"] = Tint(sat, 0.99, 0xFF);              // v0.3：0x99 → 0xFF
			newColors["DarkDefaultColor"] = Tint(sat, 0.95, 0xFF);          // v0.3：0xAA → 0xFF
			newColors["BorderColor"] = Tint(sat, 0.86, 0x55);               // 描边：保留半透明
			newColors["SecondaryBorderColor"] = Tint(sat, 0.72, 0x55);
		}
	}

	/// <summary>
	/// 进程间消息传递线程
	/// </summary>
	private void IpcWork() {
		while (isRunning) {
			// v1.3.1（P1-7 修复）：IPC 轮询线程是**唯一**的一根，异常一旦逃逸线程即死亡 ——
			// 此后第二实例转发全部失效（用户感知为"双击文件管理器没反应"），且日志无痕。
			// 退出阶段 notifyMmf 可能已被 Dispose（ObjectDisposedException），属预期。
			try {
				notifyMmf!.WaitForModified();
				var data = notifyMmf.Read();
				if (data != null) {
					// 协议说明：载荷为 UTF-8 的 "Open[|path...]" 格式（由本程序的第二实例转发写入）。
					// 在解析侧做防御：'|' 是 Win32 保留字符（仅 \\?\ 前缀路径可含），
					// 一旦真的出现就会把一条路径拆成两条，表现为"打开了一个不存在的路径"。
					// 这里过滤空段并记录可疑分段，使问题可诊断而不是静默产生错误路径
					var msg = Encoding.UTF8.GetString(data).Split('|');
					switch (msg[0]) {
					case "Open":
						// 支持一次传入多个路径（依次在新标签页打开）；
						// 用 InvokeAsync 而非 Invoke，避免 UI 线程繁忙时阻塞 IPC 轮询线程
						string[]? paths = null;
						if (msg.Length > 1) {
							var segments = msg[1..];
							// 空段（连续 '|' 或结尾 '|'）会被 OpenPath 当作无效路径，
							// 过滤掉可避免"打开空白标签"这种无意义行为
							paths = Array.FindAll(segments, static s => s.Length > 0);
							if (paths.Length != segments.Length) {
								Log("[IPC] 命令含空路径段，已忽略 " + (segments.Length - paths.Length) + " 段");
							}
							if (paths.Length == 0) {
								paths = null;
							}
						}
						_ = Dispatcher.InvokeAsync(async () => {
							// v1.2.9：异常隔离（B4B-12）——本 lambda 是 async void 语义（InvokeAsync 不上抛），
							// OpenPath 抛出的异常会直达 DispatcherUnhandledException（Handled=false）终止进程。
							// 本文件内唯一未包的 async 回调点，对齐 NewTabButton_OnClick 的 try/catch 模式
							try {
								if (paths == null) {
									await Views.MainWindow.OpenPath(null);
								} else {
									foreach (var path in paths) {
										await Views.MainWindow.OpenPath(path);
									}
								}
							} catch (Exception e) {
								Log("[IPC] 打开路径失败: " + e.Message);
							}
						});
						break;
					default:
						Log("[IPC] 未知命令: " + msg[0]);
						break;
					}
				}
			} catch (Exception e) {
				if (isRunning) {
					Log("[IPC] 轮询异常（继续运行）: " + e.Message);
				}
				Thread.Sleep(50);   // 持续异常时防忙等
			}
		}
	}

	protected override void OnExit(ExitEventArgs e) {
		// 每个清理动作独立 try/catch：任一步骤失败不应跳过后续清理。
		// 原实现顺序执行无保护，DbMain.Save() 抛异常会导致托盘图标不销毁、互斥量不释放。
		try {
			if (isRunning) {
				isRunning = false;
				TryCleanup("保存数据库", DbMain.Save);
				TryCleanup("释放托盘图标", () => notifyIconWindow?.NotifyIcon.Dispose());
				// 立即把缓冲中的设置写入注册表：原先仅在延迟计时到期后才写，
				// 用户改设置后 1 秒内退出会丢失该设置
				TryCleanup("保存待写入设置", () => {
					var cfg = Service.Resolve<IConfigureService>();
					cfg.Flush();
					// 释放注册表基键：根键是长生命周期对象，不释放会在退出时被 GC 终结器处理，
					// 而终结器线程上关闭注册表句柄可能触发异常（进程退出阶段表现为无提示错误）
					(cfg as IDisposable)?.Dispose();
				});
				TryCleanup("释放互斥量", () => mutex?.Dispose());
				TryCleanup("释放 IPC 通道", () => notifyMmf?.Dispose());
			}
		} catch (Exception ex) {
			Log("[Exit] 清理流程异常: " + ex.Message);
		}
		// v1.4.7（PF-035）：把异步日志队列中剩余的日志落盘后再退出——写线程是后台线程，
		// 不主动 Flush 会丢失最后一批日志（放在清理流程之后，覆盖清理期间产生的日志）
		FlushLog();
		base.OnExit(e);
	}

	/// <summary>
	/// 执行单项清理并隔离异常（退出路径不允许异常逃逸）
	/// </summary>
	private static void TryCleanup(string name, Action action) {
		try {
			action();
		} catch (Exception ex) {
			Log("[Exit] " + name + " 失败: " + ex.Message);
		}
	}

	/// <summary>
	/// 严重错误，需要立即退出。会记录错误Log，并弹框警告
	/// </summary>
	/// <param name="e"></param>
	public static void Fatal(Exception e) {
		Service.Resolve<ILoggerService>().Exception(e, false);
		MessageBox(IntPtr.Zero, string.Format("#FatalError".L(), e), "Fatal", MessageBoxType.IconStop);
		// 优先走正常退出流程以执行 OnExit 的清理（保存数据库、Flush 待写入设置、释放互斥量与 IPC 通道）。
		// 原实现直接 Environment.Exit(-1)：跳过全部清理，用户最近 1 秒内改的设置与本次会话的
		// 浏览记录都会丢失，互斥量也可能残留。
		// Invoke 带超时：若 Dispatcher 已停止响应（Fatal 的常见诱因），不能在等待中永久挂起，
		// 超时后回退到强制退出
		try {
			if (Current is { } app) {
				app.Dispatcher.Invoke(() => app.Shutdown(-1), DispatcherPriority.Send, TimeSpan.FromSeconds(3));
				return;
			}
		} catch (Exception ex) {
			Log("[Fatal] 正常退出流程不可用，改为强制退出: " + ex.Message);
		}
		Environment.Exit(-1);
	}
}