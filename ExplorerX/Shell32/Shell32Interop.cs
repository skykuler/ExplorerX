using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using ExplorerX.Command;
using ExplorerX.Models;
using ExplorerX.Utils;
using static ExplorerX.Win32.Win32Interop;

namespace ExplorerX.Shell32;

internal static class Shell32Interop {
	// ReSharper disable InconsistentNaming
	// ReSharper disable IdentifierTypo
	// ReSharper disable StringLiteralTypo
	// ReSharper disable UnusedMember.Global
	// ReSharper disable FieldCanBeMadeReadOnly.Global
	// ReSharper disable UnusedType.Global
	public const string IID_IShellFolder = "000214E6-0000-0000-C000-000000000046";
	public static Guid GUID_IShellFolder = new(IID_IShellFolder);

	public const string IID_IShellFolder2 = "93F2F68C-1D1B-11D3-A30E-00C04F79ABD1";

	public const string IID_IShellItem = "43826d1e-e718-42ee-bc55-a1e261c37bfe";
	public static Guid GUID_IShellItem = new(IID_IShellItem);

	public const string IID_IShellItem2 = "7E9FB0D3-919F-4307-AB2E-9B1860310C93";
	public static Guid GUID_IShellItem2 = new(IID_IShellItem2);

	public const string IID_IImageList = "46EB5926-582E-4017-9FDF-E8998DAA0950";
	public static Guid GUID_IImageList = new(IID_IImageList);

	public const string IID_IImageList2 = "192b9d83-50fc-457b-90a0-2b82a8b5dae1";
	public static Guid GUID_IImageList2 = new(IID_IImageList2);

	public const string IID_IContextMenu = "000214e4-0000-0000-c000-000000000046";
	public static Guid GUID_IContextMenu = new(IID_IContextMenu);

	public const string IID_ShellLink = "00021401-0000-0000-C000-000000000046";
	public static Guid CLSID_ShellLink = new(IID_ShellLink);

	public const string IID_IShellLink = "000214F9-0000-0000-C000-000000000046";
	public static Guid GUID_IShellLink = new(IID_IShellLink);

	public const string IID_IPersistFile = "0000010b-0000-0000-C000-000000000046";
	public static Guid GUID_IPersistFile = new(IID_IPersistFile);

	public const string IID_IPersistIDList = "1079acfc-29bd-11d3-8e0d-00c04f6837d5";
	public static Guid GUID_IPersistIDList = new(IID_IPersistIDList);

	public static Guid BHID_DataObject = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");
	public static Guid BHID_SFObject = new("3981e224-f559-11d3-8e3a-00c04f6837d5");
	public static Guid BHID_SFUIObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5");

	/// <summary>
	/// Shell操作共用的锁
	/// </summary>
	public static readonly object ShellLock = new();

	private const string Shell32 = "shell32.dll";

	// 不声明 SetLastError：SHFileOperation 的返回值本身是操作错误码（非 HRESULT），
	// 且该 API 不保证设置 last error，声明后会让调用方误用 GetLastWin32Error
	[DllImport(Shell32, CharSet = CharSet.Unicode)]
	public static extern int SHFileOperation([In, Out] ShFileOpStruct lpFileOp);

	// v1.4.7（F-027 / PF-042）：删除零调用的 SHGetMalloc 声明（原仅静态构造使用，相关属性已随 F-027 删除）
	// 与零调用的 SHGetFolderLocation 声明（全树含测试 grep 仅命中声明本身）。

	[DllImport(Shell32, SetLastError = true)]
	public static extern int SHGetSpecialFolderLocation(IntPtr hwndOwner, CSIDL nFolder, out IntPtr ppidl);

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
	public struct SHChangeNotifyEntry {
		public IntPtr pIdl;
		[MarshalAs(UnmanagedType.Bool)] public bool Recursively;
	}

	[Flags]
	public enum OpenAsInfoFlags {
		AllowRegistration = 0x00000001,   // Show "Always" checkbox
		RegisterExt = 0x00000002,   // Perform registration when user hits OK
		Exec = 0x00000004,   // Exec file after registering
		ForceRegistration = 0x00000008,   // Force the checkbox to be registration
		HideRegistration = 0x00000020,   // Vista+: Hide the "always use this file" checkbox
		UrlProtocol = 0x00000040,   // Vista+: cszFile is actually a URI scheme; show handlers for that scheme
		FileIsUri = 0x00000080    // Win8+: The location pointed to by the pcszFile parameter is given as a URI
	}

	public struct OpenAsInfo {
		[MarshalAs(UnmanagedType.LPWStr)]
		public string cszFile;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string cszClass;

		[MarshalAs(UnmanagedType.I4)]
		public OpenAsInfoFlags oaifInFlags;
	}

	[DllImport(Shell32)]
	public static extern int SHGetDesktopFolder(out IShellFolder ppshf);

	///
	/// SHGetImageList is not exported correctly in XP.  See KB316931
	/// http://support.microsoft.com/default.aspx?scid=kb;EN-US;Q316931
	/// Apparently (and hopefully) ordinal 727 isn't going to change.
	///
	[DllImport(Shell32, EntryPoint = "#727")]
	public static extern int SHGetImageList(SHIL iImageList, [In] ref Guid riid, out IntPtr ppv);

	// 必须走 Unicode 版（SHGetFileInfoW）：ANSI 版对非 ANSI 字符（如中文）路径会失败或返回乱码。
	// 返回值原生是 DWORD_PTR（成功为非 0，失败为 0），用 IntPtr 承载，判断"失败"必须用 == IntPtr.Zero
	// （原 int 类型在 64 位下会被截断，且"< 0"判断对 DWORD_PTR 无意义）
	[DllImport(Shell32, SetLastError = true, CharSet = CharSet.Unicode)]
	public static extern IntPtr SHGetFileInfo(string pszPath, FileAttribute dwFileAttributes, ref ShFileInfo psfi, int cbFileInfo, SHGFI uFlags);

	[DllImport(Shell32, SetLastError = true, CharSet = CharSet.Unicode)]
	public static extern IntPtr SHGetFileInfo(IntPtr pszPath, FileAttribute dwFileAttributes, ref ShFileInfo psfi, int cbFileInfo, SHGFI uFlags);

	// 返回 BOOL：失败时需用 GetLastError 取扩展错误信息，故声明 SetLastError
	[DllImport(Shell32, SetLastError = true, CharSet = CharSet.Auto)]
	public static extern bool ShellExecuteEx(ref ShellExecuteInfo lpExecInfo);

	// v1.4.7（PF-042）：以下零调用 extern 已删除（全树含测试 grep 仅命中声明本身）：
	// ExtractAssociatedIcon / CommandLineToArgv / SHChangeNotifyRegister / SHChangeNotifyUnregister / SHGetKnownFolderPath

	[DllImport(Shell32)]
	public static extern uint SHFormatDrive(IntPtr hwnd, uint drive, uint fmtID, uint options);

	[DllImport(Shell32)]
	public static extern int SHOpenWithDialog(IntPtr hWndParent, ref OpenAsInfo oOAI);

	[DllImport("ole32.dll")]
	public static extern int CoCreateInstance(ref Guid clsid, [MarshalAs(UnmanagedType.IUnknown)] object? inner, uint context, ref Guid uuid, out IntPtr rReturnedComObject);

	[DllImport(Shell32, CharSet = CharSet.Unicode)]
	public static extern int SHAssocEnumHandlers(string pszExtra, AssocFilter afFilter, out IEnumAssocHandlers ppEnumHandler);

	[DllImport(Shell32, CharSet = CharSet.Unicode)]
	public static extern int SHCreateItemFromParsingName(string pszPath, IBindCtx? pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem ppv);
	
	[DllImport(Shell32, CharSet = CharSet.Unicode)]
	public static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] rgpidl, out IShellItemArray ppsiItemArray);

	[DllImport(Shell32, CharSet = CharSet.Unicode)]
	public static extern int SHGetIDListFromObject([In, MarshalAs(UnmanagedType.IUnknown)] object punk, out IntPtr pidl);

	/// <summary>
	/// v1.4.7（F-001）：把 out IntPtr 取回的 COM 接口指针包装为类型化 RCW，并释放调用方持有的原始引用。
	/// Marshal.GetTypedObjectForIUnknown 会为 RCW 自己 AddRef（该引用由 ReleaseComObject 释放）；
	/// 调用方从 CoCreateInstance/BindToHandler/CreateViewObject/BindToObject/QueryInterface 等 API
	/// 得到的原始引用（+1）必须另行 Marshal.Release —— 原实现全库从未 Release，每次调用泄漏 1 个引用
	/// （正常用户路径上每次右键菜单漏 1~2 个 IContextMenu/IShellFolder 引用，慢性累积）。
	/// 约定：pUnk 必须是调用方拥有（+1）的接口指针；调用本方法后调用方不再持有它。
	/// </summary>
	public static T GetTypedObjectForIUnknown<T>(IntPtr pUnk) {
		try {
			return (T)Marshal.GetTypedObjectForIUnknown(pUnk, typeof(T));
		} finally {
			// 包装失败（如类型转换异常）也释放：该引用归调用方所有，不会再有其它释放点
			if (pUnk != IntPtr.Zero) {
				Marshal.Release(pUnk);
			}
		}
	}

	/// <summary>
	/// 释放 shell 分配的 PIDL。
	/// 注意：不要用缓存的 IMalloc COM 对象在其它线程释放——
	/// IMalloc 没有 proxy/stub，跨套间封送会失败（E_NOINTERFACE），
	/// 导致后台任务（运行在线程池 MTA 线程）持续抛异常。
	/// shell 的 PIDL 由 COM 任务分配器分配，FreeCoTaskMem 与线程无关且行为等价。
	/// </summary>
	public static void FreePidl(IntPtr pidl) {
		if (pidl == IntPtr.Zero) {
			return;
		}
		try {
			Marshal.FreeCoTaskMem(pidl);
		} catch {
			// 释放失败不抛出：调用方多为后台任务，异常会中断整个刷新流程
		}
	}

	/// <summary>
	/// 显示文件或者文件夹的属性面板
	/// </summary>
	/// <param name="item"></param>
	/// <returns></returns>
	public static void ShowProperties(FileListViewItem item) {
		var info = new ShellExecuteInfo {
			lpVerb = "properties",
			nShow = 5,
			fMask = 12  // SEE_MASK_INVOKEIDLIST
		};
		if (item is ISpecialFolder specialFolder) {
			info.lpIDList = specialFolder.IdList;
		} else {
			info.lpFile = item.FullPath;
		}
		info.cbSize = Marshal.SizeOf(info);
		ShellExecuteEx(ref info);
	}

	/// <summary>
	/// 显示一个格式化驱动器的对话框
	/// </summary>
	/// <remarks>
	/// v1.2.4（B3-08）：SHFormatDrive 内部弹模式进度对话框并涉及 COM，
	/// 原先在 Task.Run 的 MTA 线程池线程上调用（跨套间行为未定义，可能对话框不弹/异常）。
	/// 改为一次性 STA 线程执行；调用方仍拿到 Task 可等待完成。
	/// </remarks>
	public static Task ShowFormatDriveDialog(DriveInfo drive) {
		var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var thread = new Thread(() => {
			try {
				SHFormatDrive(IntPtr.Zero, (uint)(drive.Name[0] - 'A'), 0xFFFF, 0);
				tcs.SetResult(null);
			} catch (Exception e) {
				tcs.SetException(e);
			}
		}) {
			IsBackground = true
		};
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		return tcs.Task;
	}

	/// <summary>
	/// 显示一个 打开方式 对话框
	/// </summary>
	/// <param name="filePath"></param>
	public static void ShowOpenAsDialog(string filePath) {
		var info = new OpenAsInfo {
			cszClass = string.Empty,
			cszFile = filePath,
			oaifInFlags = OpenAsInfoFlags.AllowRegistration | OpenAsInfoFlags.Exec
		};
		SHOpenWithDialog(IntPtr.Zero, ref info);
	}

	/// <summary>
	/// 创建一个lnk快捷方式
	/// </summary>
	/// <param name="targetPath"></param>
	/// <param name="lnkPath"></param>
	/// <param name="description"></param>
	/// <param name="iconPath"></param>
	public static void CreateLnk(string targetPath, string lnkPath, string? description = null, string? iconPath = null) {
		Marshal.ThrowExceptionForHR(CoCreateInstance(ref CLSID_ShellLink, null, 1, ref GUID_IShellLink, out var pShellLink));
		var shellLink = GetTypedObjectForIUnknown<IShellLinkW>(pShellLink);
		// v1.2.4（B3-06）：任何一步失败（SetPath 等为 void 方法，失败抛 COMException）都必须
		// 先释放已取得的 COM 对象再抛出——原先直接冒出会泄漏 RCW（等 GC 终结器兜底）
		try {
			shellLink.SetPath(targetPath);
			if (description != null) {
				shellLink.SetDescription(description);
			}
			if (iconPath != null) {
				shellLink.SetIconLocation(iconPath, 1);
			}
			var hrQuery = Marshal.QueryInterface(pShellLink, ref GUID_IPersistFile, out var pPersistFile);
			Marshal.ThrowExceptionForHR(hrQuery);
			var persistFile = GetTypedObjectForIUnknown<IPersistFile>(pPersistFile);
			try {
				Marshal.ThrowExceptionForHR(persistFile.Save(lnkPath, true));
			} finally {
				Marshal.ReleaseComObject(persistFile);
			}
		} finally {
			Marshal.ReleaseComObject(shellLink);
		}
	}

	/// <summary>
	/// 获取lnk快捷方式的目标
	/// </summary>
	/// <param name="lnkPath"></param>
	/// <returns>目标路径；获取失败（链接损坏、目标不可解析等）返回 null</returns>
	public static string? GetLnkTargetPath(string lnkPath) {
		Marshal.ThrowExceptionForHR(CoCreateInstance(ref CLSID_ShellLink, null, 1, ref GUID_IShellLink, out var pShellLink));
		var shellLink = GetTypedObjectForIUnknown<IShellLinkW>(pShellLink);
		var exception = Marshal.GetExceptionForHR(Marshal.QueryInterface(pShellLink, ref GUID_IPersistFile, out var pPersistFile));
		if (exception != null) {
			Marshal.ReleaseComObject(shellLink);
			throw exception;
		}
		var persistFile = GetTypedObjectForIUnknown<IPersistFile>(pPersistFile);
		exception = Marshal.GetExceptionForHR(persistFile.Load(lnkPath, 0));
		if (exception != null) {
			Marshal.ReleaseComObject(persistFile);
			Marshal.ReleaseComObject(shellLink);
			throw exception;
		}
		// 原缓冲仅 260 字符：长路径（深目录/超 MAX_PATH）会被截断或直接失败。
		// 用 4096 字符缓冲，且必须检查 GetPath 的 HRESULT——失败时缓冲内容不可信，返回 null 让调用方降级
		var sb = new StringBuilder(4096);
		var hr = shellLink.GetPath(sb, sb.Capacity, IntPtr.Zero, SLGP.RawPath);
		Marshal.ReleaseComObject(persistFile);
		Marshal.ReleaseComObject(shellLink);
		return hr < 0 ? null : sb.ToString();
	}

	// v1.4.7（F-027）：删除 Malloc / DesktopFolder / ShellObjectsAvailable 三个只写死成员
	// （全树含测试与反射字符串 grep 确认零读取；静态构造也不再创建它们持有的 COM 对象）

	// ReSharper disable once PrivateFieldCanBeConvertedToLocalVariable
	private static readonly Thread loadIconThread;

	/// <summary>
	/// 图标队列的"有新请求"信号。
	/// 用 SemaphoreSlim 替代 ManualResetEvent：SemaphoreSlim 在无竞争时是纯托管的
	/// （不创建内核事件对象），信号不丢失（多计数），高并发请求时开销显著更低。
	/// </summary>
	private static readonly SemaphoreSlim loadIconSignal = new(0);

	/// <summary>
	/// 图标加载请求队列（无锁并发队列，避免每次请求的锁竞争）
	/// </summary>
	private static readonly ConcurrentQueue<LoadIconRequest> loadIconRequests = new();

	// ── B2 性能基线统计 ────────────────────────────────────────────
	// 量化"一请求一往返"（每次 GetLargeIcon 都排队 + 同步等待单线程处理）的真实成本：
	// 均等待 × 请求数 = 批量提交优化的收益上限。基线数据用于决定是否值得改造。
	private static long iconStatCount;
	private static long iconStatWaitTicks;
	private static long iconStatMaxWaitMs;

	/// <summary>
	/// 图标加载统计快照（B2 性能基线）。输出累计请求数、平均等待、最长等待。
	/// </summary>
	public static string IconStatsSnapshot() {
		var count = Interlocked.Read(ref iconStatCount);
		var ticks = Interlocked.Read(ref iconStatWaitTicks);
		var maxWait = Interlocked.Read(ref iconStatMaxWaitMs);
		var avg = count > 0 ? ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / count : 0;
		return "图标请求=" + count + " 均等待=" + avg.ToString("F2") + "ms 最长=" + maxWait + "ms";
	}

	/// <summary>更新最长等待（无锁 CAS 循环）</summary>
	private static void UpdateMaxWait(long valueMs) {
		long current;
		while ((current = Interlocked.Read(ref iconStatMaxWaitMs)) < valueMs) {
			if (Interlocked.CompareExchange(ref iconStatMaxWaitMs, valueMs, current) == current) {
				break;
			}
		}
	}

	/// <summary>
	/// v1.2.4（B3-02）：原子的"图标所有权交接/放弃"。
	/// 把 Icon 字段原子交换为 IntPtr.Zero 的线程获得 HICON 的处置权（负责 DestroyIcon）：
	/// worker 侧交接失败（拿到 0）→ 调用方已超时放弃并回收过/或将回收；
	/// 调用方侧交换失败 → worker 已回收（Exchange 先行）。保证任一交错下恰好销毁一次。
	/// </summary>
	private static IntPtr TakeIconOwnership(LoadIconRequest request) {
		return Interlocked.Exchange(ref request.Icon, IntPtr.Zero);
	}

	/// <summary>
	/// 静态构造：启动图标加载线程。
	/// v1.4.7（F-027）：原这里还用 SHGetMalloc/SHGetDesktopFolder 创建并缓存
	/// Malloc/DesktopFolder/ShellObjectsAvailable 三个成员，但全树（含测试/反射字符串）零读取——
	/// 每次进程启动白做两次 shell COM 初始化并永久持有 RCW（SHGetDesktopFolder 异常时还会打一条
	/// 误导性日志），已整段删除。
	/// </summary>
	static Shell32Interop() {
		loadIconThread = new Thread(LoadIconThreadWork) {
			IsBackground = true
		};
		loadIconThread.SetApartmentState(ApartmentState.STA);
		loadIconThread.Start();
	}

	public static void Initialize() { }

	/// <summary>
	/// 一次图标加载请求。
	/// 完成通知用 TaskCompletionSource（纯托管对象）而非 ManualResetEvent（内核对象）：
	/// 创建内核事件的开销约为托管对象的数十倍，且长期占用内核资源，
	/// 在大目录（数千文件）逐项加载图标时是明显的性能负担。
	/// </summary>
	private sealed class LoadIconRequest {
		public readonly int Index;
		public readonly ILD Flags;
		public IntPtr Icon;

		/// <summary>
		/// v1.2.4（B3-02）：调用方是否已放弃该请求。
		/// 调用方 3 秒超时后不再等待；worker 稍后完成 GetIcon 时若发现已放弃，
		/// 必须自行 DestroyIcon 回收刚分配的 HICON（否则每次超时泄漏 1 个图标句柄）。
		/// volatile：worker 与调用方跨线程读写
		/// </summary>
		public volatile bool Abandoned;

		/// <summary>
		/// 完成结果（HRESULT）。用 RunContinuationsAsynchronously 避免续体同步阻塞消费线程
		/// </summary>
		public readonly TaskCompletionSource<int> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public LoadIconRequest(int index, ILD flags, IntPtr icon) {
			Index = index;
			Flags = flags;
			Icon = icon;
		}
	}

	/// <summary>
	/// 图标加载线程是否可用（0=未就绪，1=就绪，-1=初始化失败）。
	/// 初始化失败时必须让调用方快速失败，否则每次取图标都会永久阻塞（表现为整个程序假死）。
	/// </summary>
	private static int iconThreadState;

	/// <summary>图标加载超时（毫秒）：超过则视为加载失败并回退到默认图标，避免 UI 线程无限等待</summary>
	private const int IconLoadTimeoutMs = 3000;

	private static void LoadIconThreadWork() {
		IImageList? jumboImageList = null;
		try {
			// 初始化必须在 try 内：若失败（如旧系统的 SHIL_Jumbo 不可用），
			// 线程会退出而调用方仍在等待 → 每次取图标都永久阻塞。
			Marshal.ThrowExceptionForHR(SHGetImageList(SHIL.Jumbo, ref GUID_IImageList, out var pJumboImageList));
			// v1.4.7（F-001）：经 Helper 包装（内部释放原始引用）
			jumboImageList = GetTypedObjectForIUnknown<IImageList>(pJumboImageList);
			Volatile.Write(ref iconThreadState, 1);   // 就绪
		} catch (Exception e) {
			Volatile.Write(ref iconThreadState, -1);  // 失败：调用方立即失败
			App.Log("[Icon] 图标加载线程初始化失败: " + e.Message);
			// 排空并唤醒所有等待者，避免它们超时等待
			while (loadIconRequests.TryDequeue(out var pending)) {
				pending.Completion.TrySetResult(unchecked((int)0x80004005));  // E_FAIL
			}
			return;
		}

		while (true) {
			loadIconSignal.Wait();
			while (loadIconRequests.TryDequeue(out var request)) {
				try {
					var hr = jumboImageList!.GetIcon(request.Index, request.Flags, ref request.Icon);
					// v1.2.4（B3-02）：GetIcon 成功即产生了一个必须有人销毁的 HICON。
					// 通过原子交接取得处置权：拿到的非零才需要销毁；拿到 0 说明
					// 调用方已超时放弃并自行回收（或即将回收），worker 不得再碰
					if (hr == 0 && request.Abandoned) {
						var owned = TakeIconOwnership(request);
						if (owned != IntPtr.Zero) {
							DestroyIcon(owned);
						}
					}
					request.Completion.TrySetResult(hr);
				} catch (Exception e) {
					// 异常必须在此隔离：本线程是唯一的图标加载线程，
					// 若异常逃逸会使线程退出，之后所有图标请求将永久等待（如同死锁）。
					// 用 TrySetResult 传递失败码，让调用方按 HRESULT 失败路径处理。
					// 注意：GetIcon 抛异常时 request.Icon 仍为 0（或调用方初值），无需回收
					request.Completion.TrySetResult(e.HResult);
				}
			}
		}
	}

	/// <summary>
	/// 在STA线程上执行，获取大图标
	/// </summary>
	/// <param name="i"></param>
	/// <param name="flags"></param>
	/// <param name="pIcon"></param>
	/// <returns></returns>
	public static int GetLargeIcon(int i, ILD flags, ref IntPtr pIcon) {
		// 线程初始化失败：直接失败，不进入等待（否则调用方永久阻塞）
		if (Volatile.Read(ref iconThreadState) < 0) {
			return unchecked((int)0x80004005);  // E_FAIL
		}
		Interlocked.Increment(ref iconStatCount);   // B2 基线：请求计数
		var statStart = System.Diagnostics.Stopwatch.GetTimestamp();
		var request = new LoadIconRequest(i, flags, pIcon);
		loadIconRequests.Enqueue(request);
		loadIconSignal.Release();
		// 带超时等待：即使加载线程异常终止（理论上不会，已隔离），
		// 也不会让调用方（通常是 UI 线程）无限期挂起
		var completed = request.Completion.Task.Wait(IconLoadTimeoutMs);
		// B2 基线：等待耗时统计（含超时路径——超时同样是真实成本）
		var waitTicks = System.Diagnostics.Stopwatch.GetTimestamp() - statStart;
		Interlocked.Add(ref iconStatWaitTicks, waitTicks);
		UpdateMaxWait(waitTicks * 1000 / System.Diagnostics.Stopwatch.Frequency);
		if (!completed) {
			// v1.2.4（B3-02）：标记放弃后，若 worker 稍后才完成 GetIcon，会因 Abandoned==true
			// 通过原子交接（TakeIconOwnership）自行回收；若 worker 恰在本线程置位标志【之前】
			// 已完成（Abandoned 当时还是 false，worker 未回收），则在此处由本线程接管回收：
			// Exchange 返回非零 = 处置权归本线程，销毁；返回 0 = worker 已回收或图标未产出。
			request.Abandoned = true;
			var orphaned = TakeIconOwnership(request);
			// v1.4.7（F-008）：只要能通过原子交接换到非零 HICON，说明 worker 的 GetIcon 已写出该句柄；
			// 此后 worker 再 TakeIconOwnership 必得 0、不会复用/销毁它——无条件销毁即"恰好一次"。
			// 原附加条件（Task 已完成且 hr==0）在"worker 已写 Icon 但尚未 TrySetResult"的竞态窗口
			// 不成立 → orphaned 非零却不 DestroyIcon → HICON 泄漏。
			if (orphaned != IntPtr.Zero) {
				DestroyIcon(orphaned);
			}
			request.Completion.TrySetResult(unchecked((int)0x800700B7));  // ERROR_TIMEOUT 语义
			return unchecked((int)0x800700B7);
		}
		pIcon = request.Icon;
		return request.Completion.Task.Result;
	}

	/// <summary>
	/// 构建文件/文件夹的系统右键菜单（构建后不自动打开，调用方可插入自定义项再打开）
	/// </summary>
	/// <returns>构建好的菜单；无法构建时返回 null</returns>
	public static ContextMenu? BuildShellContextMenu(params string[] fullPaths) {
		if (fullPaths.Length == 0) {
			throw new ArgumentOutOfRangeException(nameof(fullPaths));
		}
		var list = new List<(IntPtr pidl, IShellItem item)>();
		IShellItemArray? itemArray = null;
		var hMenuCtx = IntPtr.Zero;
		IContextMenu? menu = null;
		var typeStrBuf = IntPtr.Zero;
		try {
			foreach (var fullPath in fullPaths) {
				if (string.IsNullOrWhiteSpace(fullPath)) {
					continue;
				}
				Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(fullPath, null, GUID_IShellItem, out var item));
				Marshal.ThrowExceptionForHR(SHGetIDListFromObject(item, out var pidl));
				if (pidl == IntPtr.Zero) {
					Marshal.ReleaseComObject(item);
					continue;
				}
				list.Add((pidl, item));
			}
			if (list.Count == 0) {
				return null;
			}

			Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)list.Count, list.Select(i => i.pidl).ToArray(), out itemArray));

			// PIDL 已交给 itemArray（其内部已复制），此处即可释放：
			// 原先从不释放，每次右键泄漏 N 个 shell 分配的 PIDL。
			// 释放后把元素置零，避免 finally 中二次释放（重复 FreeCoTaskMem 会破坏堆）
			for (var i = 0; i < list.Count; i++) {
				FreePidl(list[i].pidl);
				list[i] = (IntPtr.Zero, list[i].item);
			}

			itemArray.BindToHandler(IntPtr.Zero, BHID_SFUIObject, GUID_IContextMenu, out var pMenu);
			menu = GetTypedObjectForIUnknown<IContextMenu>(pMenu);
			hMenuCtx = CreatePopupMenu();

			// cch=511 是字符数，宽字符每字符 2 字节——原 512 字节缓冲区不足导致堆溢出
			typeStrBuf = Marshal.AllocCoTaskMem(1024);
			var mii = new MenuItemInfo {
				cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(),
				fMask = MenuItemInfoMask.Bitmap | MenuItemInfoMask.FType | MenuItemInfoMask.String | MenuItemInfoMask.ID | MenuItemInfoMask.Submenu,
				dwTypeData = typeStrBuf,
				cch = 511
			};

			// CMF.CanRename：告知 shell 宿主支持重命名，shell 会自行在菜单中提供"重命名"项
			// （重命名由系统提供，位置与文字与系统文件管理器完全一致，无需自行拼装）
			Marshal.ThrowExceptionForHR(menu.QueryContextMenu(hMenuCtx, 0, 1, 0x7FFF, CMF.Explore | CMF.ItemMenu | CMF.CanRename));
			var contextMenu = new ContextMenu();
			// v1.2.4（B3-07）：多路径加引号——解析 lpParameters 的处理器会把空格分隔的
			// 含空格路径拆成多段（主通道是 IDataObject，此处仅兜底，但仍需格式正确）
			var paramters = string.Join(" ", fullPaths.Select(p => "\"" + p + "\""));
			EnumerateContextMenu(contextMenu.Items, menu, hMenuCtx, typeStrBuf, ref mii, paramters, null);

			// 成功：菜单资源交由 Closed 事件释放（幂等释放器保证只释放一次）；
			// v1.4.7（F-011）：同时登记到弱表，供调用方在"构建成功但从未打开"的异常路径兜底释放
			var resources = new ShellMenuResources(hMenuCtx, menu);
			hMenuCtx = IntPtr.Zero;
			menu = null;
			RegisterShellMenuResources(contextMenu, resources);
			return contextMenu;
		} finally {
			// 统一清理：正常路径下这些字段已被置空（交给 Closed 事件），
			// 异常路径下由此处释放，避免缓冲/菜单/COM 泄漏
			if (typeStrBuf != IntPtr.Zero) {
				Marshal.FreeCoTaskMem(typeStrBuf);
			}
			if (itemArray != null) {
				Marshal.ReleaseComObject(itemArray);
			}
			foreach (var (pidl, item) in list) {
				FreePidl(pidl);            // 幂等：已释放的为 IntPtr.Zero 或已被上面释放，重复释放无副作用（FreeCoTaskMem 内部判空）
				Marshal.ReleaseComObject(item);
			}
			if (hMenuCtx != IntPtr.Zero) {
				DestroyMenu(hMenuCtx);
			}
			if (menu != null) {
				Marshal.ReleaseComObject(menu);
			}
		}
	}

	/// <summary>
	/// 在鼠标处显示文件或者文件夹的右键菜单
	/// </summary>
	/// <param name="fullPaths"></param>
	public static void ShowShellContextMenu(params string[] fullPaths) {
		var contextMenu = BuildShellContextMenu(fullPaths);
		if (contextMenu != null) {
			// v1.4.7（F-011）：IsOpen 抛异常时兜底释放菜单资源后再抛出（原实现漏掉 HMENU+IContextMenu）
			OpenShellContextMenu(contextMenu);
		}
	}

	/// <summary>
	/// 构建文件夹"背景"右键菜单（右键空白处弹出的菜单，与系统资源管理器一致）。
	/// 与 BuildShellContextMenu（项目菜单）的本质区别：
	/// 1. 获取途径：IShellFolder.CreateViewObject（视图背景对象），而非 BHID_SFUIObject（项目 UI 对象）；
	/// 2. 查询标志：不带 CMF.ItemMenu（ItemMenu 表示"视图内项目菜单"，传了 shell 就会生成
	///    打开/编辑/发送到等项目操作，而非 查看/排序/刷新/粘贴/新建 等背景操作）；
	/// 3. InvokeCommand：lpDirectory 传文件夹路径（背景菜单动词依赖它定位工作目录）、
	///    lpParameters 传 null（没有"被操作的项目"）。
	/// </summary>
	/// <param name="folderPath">目标文件夹的完整路径</param>
	/// <param name="onNewFolderCommand">v1.4.3：非 null 时，菜单中的"新建 → 文件夹"命令
	/// 不再走 shell InvokeCommand，改为执行本回调（程序内建创建 → 新建后自动进入内联重命名）；
	/// null 时保持原生行为</param>
	/// <returns>构建好的菜单；无法构建时返回 null</returns>
	public static ContextMenu? BuildShellBackgroundContextMenu(string folderPath, Action? onNewFolderCommand = null) {
		if (string.IsNullOrWhiteSpace(folderPath)) {
			throw new ArgumentException("文件夹路径为空", nameof(folderPath));
		}
		var hMenuCtx = IntPtr.Zero;
		IContextMenu? menu = null;
		var typeStrBuf = IntPtr.Zero;
		IShellFolder? folder = null;
		IShellItem? item = null;
		try {
			// 路径 → IShellItem → BHID_SFObject（注意：是 SFObject 拿 IShellFolder 本体，不是 SFUIObject）
			Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(folderPath, null, GUID_IShellItem, out item));
			var hr = item.BindToHandler(null, BHID_SFObject, GUID_IShellFolder, out var pFolder);
			Marshal.ThrowExceptionForHR(hr);
			folder = GetTypedObjectForIUnknown<IShellFolder>(pFolder);
			Marshal.ReleaseComObject(item);
			item = null;

			// CreateViewObject 是"文件夹背景菜单"的正规获取途径（系统资源管理器同款）
			Marshal.ThrowExceptionForHR(folder.CreateViewObject(IntPtr.Zero, GUID_IContextMenu, out var pMenu));
			menu = GetTypedObjectForIUnknown<IContextMenu>(pMenu);
			hMenuCtx = CreatePopupMenu();

			// cch=511 是字符数，宽字符每字符 2 字节——同 BuildShellContextMenu 的缓冲区尺寸约定
			typeStrBuf = Marshal.AllocCoTaskMem(1024);
			var mii = new MenuItemInfo {
				cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(),
				fMask = MenuItemInfoMask.Bitmap | MenuItemInfoMask.FType | MenuItemInfoMask.String | MenuItemInfoMask.ID | MenuItemInfoMask.Submenu,
				dwTypeData = typeStrBuf,
				cch = 511
			};

			// 关键：不带 CMF.ItemMenu（否则 shell 会生成项目菜单而非背景菜单）；
			// 不带 CMF.CanRename（背景菜单语义下无意义，shell 也不会为背景提供重命名项）
			Marshal.ThrowExceptionForHR(menu.QueryContextMenu(hMenuCtx, 0, 1, 0x7FFF, CMF.Explore));
			var contextMenu = new ContextMenu();
			EnumerateContextMenu(contextMenu.Items, menu, hMenuCtx, typeStrBuf, ref mii, string.Empty, folderPath, onNewFolderCommand);

			// 成功：菜单资源交由 Closed 事件释放（幂等释放器保证只释放一次）；
			// v1.4.7（F-011）：同时登记到弱表，供调用方在"构建成功但从未打开"的异常路径兜底释放
			var resources = new ShellMenuResources(hMenuCtx, menu);
			hMenuCtx = IntPtr.Zero;
			menu = null;
			RegisterShellMenuResources(contextMenu, resources);
			return contextMenu;
		} finally {
			// 统一清理：正常路径下 hMenuCtx/menu 已置空（交给 Closed 事件），异常路径由此处释放
			if (typeStrBuf != IntPtr.Zero) {
				Marshal.FreeCoTaskMem(typeStrBuf);
			}
			if (folder != null) {
				Marshal.ReleaseComObject(folder);
			}
			if (item != null) {
				Marshal.ReleaseComObject(item);
			}
			if (hMenuCtx != IntPtr.Zero) {
				DestroyMenu(hMenuCtx);
			}
			if (menu != null) {
				Marshal.ReleaseComObject(menu);
			}
		}
	}

	/// <summary>
	/// 在鼠标处显示文件夹"背景"右键菜单（右键空白处，与系统资源管理器一致；按路径定位）
	/// </summary>
	/// <param name="folderPath">目标文件夹的完整路径</param>
	/// <param name="onNewFolderCommand">v1.4.3：语义同 <see cref="BuildShellBackgroundContextMenu"/>；
	/// 非 null 时"新建 → 文件夹"改走该回调</param>
	public static void ShowShellBackgroundContextMenu(string folderPath, Action? onNewFolderCommand = null) {
		var contextMenu = BuildShellBackgroundContextMenu(folderPath, onNewFolderCommand);
		if (contextMenu != null) {
			// v1.4.7（F-011）：IsOpen 抛异常时兜底释放菜单资源后再抛出
			OpenShellContextMenu(contextMenu);
		}
	}

	/// <summary>
	/// 在鼠标处显示文件夹"背景"右键菜单（右键空白处，与系统资源管理器一致；
	/// 按 CSIDL 定位——主页/此电脑等特殊文件夹走这条路径）
	/// </summary>
	/// <param name="csidl">特殊文件夹的 CSIDL 值</param>
	public static void ShowShellBackgroundContextMenu(CSIDL csidl) {
		var pidl = IntPtr.Zero;
		var hMenuCtx = IntPtr.Zero;
		IContextMenu? menu = null;
		var typeStrBuf = IntPtr.Zero;
		IShellFolder? folder = null;
		try {
			// CSIDL → 绝对 PIDL → desktop.BindToObject 拿该文件夹的 IShellFolder
			Marshal.ThrowExceptionForHR(SHGetSpecialFolderLocation(IntPtr.Zero, csidl, out pidl));
			Marshal.ThrowExceptionForHR(SHGetDesktopFolder(out var desktop));
			var hrDesktop = desktop.BindToObject(pidl, IntPtr.Zero, GUID_IShellFolder, out var pFolder);
			Marshal.ThrowExceptionForHR(hrDesktop);
			folder = GetTypedObjectForIUnknown<IShellFolder>(pFolder);
			Marshal.ReleaseComObject(desktop);   // desktop 仅用于定位，用完即释
			// PIDL 只用于 BindToObject 定位，绑定完成后即无用处
			FreePidl(pidl);
			pidl = IntPtr.Zero;

			// CreateViewObject 是"文件夹背景菜单"的正规获取途径（系统资源管理器同款）
			Marshal.ThrowExceptionForHR(folder.CreateViewObject(IntPtr.Zero, GUID_IContextMenu, out var pMenu));
			menu = GetTypedObjectForIUnknown<IContextMenu>(pMenu);
			hMenuCtx = CreatePopupMenu();

			// cch=511 是字符数，宽字符每字符 2 字节——同 BuildShellContextMenu 的缓冲区尺寸约定
			typeStrBuf = Marshal.AllocCoTaskMem(1024);
			var mii = new MenuItemInfo {
				cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(),
				fMask = MenuItemInfoMask.Bitmap | MenuItemInfoMask.FType | MenuItemInfoMask.String | MenuItemInfoMask.ID | MenuItemInfoMask.Submenu,
				dwTypeData = typeStrBuf,
				cch = 511
			};

			// 关键：不带 CMF.ItemMenu（否则 shell 会生成项目菜单而非背景菜单）
			Marshal.ThrowExceptionForHR(menu.QueryContextMenu(hMenuCtx, 0, 1, 0x7FFF, CMF.Explore));
			var contextMenu = new ContextMenu();
			// invokeDirectory 传 null 是有意的：CSIDL 定位的是特殊文件夹（主页/此电脑等），
			// 没有文件系统工作目录可供 lpDirectory 指向——与路径版（BuildShellBackgroundContextMenu 传 folderPath）的差异即在此
			EnumerateContextMenu(contextMenu.Items, menu, hMenuCtx, typeStrBuf, ref mii, string.Empty, null);

			var resources = new ShellMenuResources(hMenuCtx, menu);
			hMenuCtx = IntPtr.Zero;
			menu = null;
			// v1.4.7（F-011）：Closed 订阅先于 IsOpen=true；打开失败时由 OpenShellContextMenu 兜底释放
			RegisterShellMenuResources(contextMenu, resources);
			OpenShellContextMenu(contextMenu);
		} finally {
			if (typeStrBuf != IntPtr.Zero) {
				Marshal.FreeCoTaskMem(typeStrBuf);
			}
			if (folder != null) {
				Marshal.ReleaseComObject(folder);
			}
			FreePidl(pidl);   // 幂等（内部判空）：正常路径已置零
			if (hMenuCtx != IntPtr.Zero) {
				DestroyMenu(hMenuCtx);
			}
			if (menu != null) {
				Marshal.ReleaseComObject(menu);
			}
		}
	}

	/// <summary>
	/// 在鼠标处显示文件或者文件夹的系统右键菜单（特殊文件夹，按 CSIDL 定位）
	/// </summary>
	/// <param name="csidls"></param>
	public static void ShowShellContextMenu(params CSIDL[] csidls) {
		if (csidls.Length == 0) {
			throw new ArgumentOutOfRangeException(nameof(csidls));
		}
		var pidls = new IntPtr[csidls.Length];
		IShellItemArray? itemArray = null;
		var hMenuCtx = IntPtr.Zero;
		IContextMenu? menu = null;
		var typeStrBuf = IntPtr.Zero;
		try {
			for (var i = 0; i < csidls.Length; i++) {
				Marshal.ThrowExceptionForHR(SHGetSpecialFolderLocation(IntPtr.Zero, csidls[i], out var ppidl));
				pidls[i] = ppidl;
			}

			Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)csidls.Length, pidls, out itemArray));
			// 释放 PIDL（同 BuildShellContextMenu：原先从不释放，每次右键泄漏）
			for (var i = 0; i < pidls.Length; i++) {
				FreePidl(pidls[i]);
				pidls[i] = IntPtr.Zero;
			}

			itemArray.BindToHandler(IntPtr.Zero, BHID_SFUIObject, GUID_IContextMenu, out var pMenu);
			menu = GetTypedObjectForIUnknown<IContextMenu>(pMenu);
			hMenuCtx = CreatePopupMenu();

			// cch=511 是字符数，宽字符每字符 2 字节——原 512 字节缓冲区不足导致堆溢出
			typeStrBuf = Marshal.AllocCoTaskMem(1024);
			var mii = new MenuItemInfo {
				cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(),
				fMask = MenuItemInfoMask.Bitmap | MenuItemInfoMask.FType | MenuItemInfoMask.String | MenuItemInfoMask.ID | MenuItemInfoMask.Submenu,
				dwTypeData = typeStrBuf,
				cch = 511
			};

			Marshal.ThrowExceptionForHR(menu.QueryContextMenu(hMenuCtx, 0, 1, 0x7FFF, CMF.Explore | CMF.ItemMenu));
			var contextMenu = new ContextMenu();
			// v1.2.4（B3-07）：同 BuildShellContextMenu，lpParameters 多路径加引号
			var paramters = string.Join(" ", csidls);
			EnumerateContextMenu(contextMenu.Items, menu, hMenuCtx, typeStrBuf, ref mii, paramters, null);

			var resources = new ShellMenuResources(hMenuCtx, menu);
			hMenuCtx = IntPtr.Zero;
			menu = null;
			// v1.4.7（F-011）：原实现 IsOpen=true 写在 Closed+= 之前（顺序不一致）；
			// 统一为"先订阅 Closed，再打开"，打开失败由 OpenShellContextMenu 兜底释放
			RegisterShellMenuResources(contextMenu, resources);
			OpenShellContextMenu(contextMenu);
		} finally {
			// 统一清理：正常路径下已置空（交给 Closed 事件），异常路径由此处释放
			if (typeStrBuf != IntPtr.Zero) {
				Marshal.FreeCoTaskMem(typeStrBuf);
			}
			if (itemArray != null) {
				Marshal.ReleaseComObject(itemArray);
			}
			foreach (var pidl in pidls) {
				FreePidl(pidl);   // 幂等（内部判空）
			}
			if (hMenuCtx != IntPtr.Zero) {
				DestroyMenu(hMenuCtx);
			}
			if (menu != null) {
				Marshal.ReleaseComObject(menu);
			}
		}
	}

	/// <summary>
	/// 右键菜单的原生资源（弹出菜单句柄 + 上下文菜单 COM 对象）。
	/// 用幂等 Dispose 统一"菜单关闭时"与"异常路径"两种释放时机，
	/// 避免重复释放（DestroyMenu/ReleaseComObject 二次调用会抛异常）。
	/// </summary>
	private sealed class ShellMenuResources : IDisposable {
		private IntPtr hMenuCtx;
		private IContextMenu? menu;
		private int disposed;

		public ShellMenuResources(IntPtr hMenuCtx, IContextMenu menu) {
			this.hMenuCtx = hMenuCtx;
			this.menu = menu;
		}

		public void Dispose() {
			if (Interlocked.Exchange(ref disposed, 1) != 0) {
				return;
			}
			if (hMenuCtx != IntPtr.Zero) {
				try { DestroyMenu(hMenuCtx); } catch { }
				hMenuCtx = IntPtr.Zero;
			}
			if (menu != null) {
				try { Marshal.ReleaseComObject(menu); } catch { }
				menu = null;
			}
		}
	}

	/// <summary>v1.4.7（F-011）：菜单 → 原生资源释放器的弱引用登记表（不延长菜单生命周期）</summary>
	private static readonly ConditionalWeakTable<ContextMenu, ShellMenuResources> ShellMenuResourceTable = new();

	/// <summary>
	/// v1.4.7（F-011）：挂接 Closed 释放并登记兜底入口。
	/// 幂等 Dispose：Closed 触发与调用方 Exception 路径兜底可重复调用同一释放器。
	/// </summary>
	private static void RegisterShellMenuResources(ContextMenu contextMenu, ShellMenuResources resources) {
		ShellMenuResourceTable.Add(contextMenu, resources);
		contextMenu.Closed += (_, _) => resources.Dispose();
	}

	/// <summary>
	/// v1.4.7（F-011）：兜底释放"已构建但从未打开"的 shell 菜单原生资源（HMENU + IContextMenu）。
	/// Build* 返回的菜单只把释放挂在 Closed 事件上——若菜单在 IsOpen=true 之前/之时抛异常而从未打开，
	/// Closed 永不触发 → HMENU + IContextMenu 永久泄漏。调用方在 catch 中调用本方法兜底；
	/// 与 Closed 上挂的 Dispose 共用幂等计数，重复调用安全。
	/// </summary>
	public static void DisposeShellMenuResources(ContextMenu contextMenu) {
		if (ShellMenuResourceTable.TryGetValue(contextMenu, out var resources)) {
			resources.Dispose();
		}
	}

	/// <summary>
	/// v1.4.7（F-011）：打开已构建的 shell 菜单；IsOpen 抛异常时菜单从未显示、Closed 永不触发，
	/// 在此兜底释放原生资源后再抛出（调用方各自走回退菜单逻辑）。
	/// </summary>
	private static void OpenShellContextMenu(ContextMenu contextMenu) {
		try {
			contextMenu.IsOpen = true;
		} catch {
			DisposeShellMenuResources(contextMenu);
			throw;
		}
	}

	/// <summary>
	/// 遍历原生菜单生成 WPF 菜单项
	/// </summary>
	/// <param name="collection">WPF 菜单项集合（顶层或子菜单）</param>
	/// <param name="menu">原生 IContextMenu</param>
	/// <param name="hMenuCtx">原生菜单句柄（顶层或子菜单）</param>
	/// <param name="typeStrBuf">菜单项文字缓冲区</param>
	/// <param name="mii">菜单项信息结构</param>
	/// <param name="paramters">InvokeCommand 的 lpParameters（被右键对象的路径列表，空格分隔）</param>
	/// <param name="invokeDirectory">InvokeCommand 的 lpDirectory（背景菜单传目标文件夹路径，
	/// 项目菜单传 null——部分背景菜单动词（如"在此处打开 PowerShell"）依赖工作目录才能定位）</param>
	/// <param name="onNewFolderCommand">v1.4.3：非 null 时，"新建 → 文件夹"菜单项改挂本回调
	/// （程序内建创建 → 新建后自动进入内联重命名）；null 时保持原生 InvokeCommand 行为。
	/// 仅背景菜单传入，项目菜单恒为 null</param>
	private static void EnumerateContextMenu(in ItemCollection collection, IContextMenu menu, IntPtr hMenuCtx, IntPtr typeStrBuf, ref MenuItemInfo mii, string paramters, string? invokeDirectory, Action? onNewFolderCommand = null) {
		var itemCount = GetMenuItemCount(hMenuCtx);
		for (uint i = 0; i < itemCount; i++) {
			mii.cch = 511;
			var hr = GetMenuItemInfo(hMenuCtx, i, true, ref mii);
			if (!hr) {
				continue;
			}
			switch (mii.fType) {
			case MenuItemType.String: {
				var header = Marshal.PtrToStringUni(typeStrBuf, (int)mii.cch);
				var indexOfAnd = header.IndexOf('&');
				if (indexOfAnd != -1 && indexOfAnd < header.Length - 1) {
					// item.InputGestureText = char.ToUpper(header[indexOfAnd + 1]).ToString();
					if (indexOfAnd == 0) {
						header = header[1..];
					} else if (indexOfAnd < header.Length - 2 && header[indexOfAnd - 1] == '(' && header[indexOfAnd + 2] == ')') {
						header = header[..(indexOfAnd - 1)] + header[(indexOfAnd + 3)..];
					} else {
						header = header[..indexOfAnd] + header[(indexOfAnd + 1)..];
					}
				}
				var item = new MenuItem {
					Header = header
				};

				// 命令
				var id = GetMenuItemID(hMenuCtx, i);
				if (id is not uint.MinValue and not uint.MaxValue) {
					if (onNewFolderCommand != null && IsShellNewFolderCommand(menu, id, header)) {
						// v1.4.3（用户反馈修复）：shell 背景菜单的"新建 → 文件夹"改挂宿主回调，
						// 走程序内建创建逻辑（CreateCommand → 新建完成后自动进入内联重命名）
						item.Command = new SimpleCommand(onNewFolderCommand);
					} else {
						item.Command = new SimpleCommand(() => {
							// 传的是 ANSI 版 CMINVOKECOMMANDINFO（fMask 未带 CMIC_MASK_UNICODE）：
							// lpParameters/lpDirectory 按 LPStr（ANSI）封送，与结构体声明保持一致。
							// 已知限制：多选路径中含非 ANSI 字符（如 emoji/部分生僻字）时该动词可能失效，
							// 如需彻底解决需改用 CMINVOKECOMMANDINFOEX + CMIC_MASK_UNICODE（暂不实现）
							var cmi = new CtxMenuInvokeCommandInfo {
								cbSize = Marshal.SizeOf<CtxMenuInvokeCommandInfo>(),
								fMask = 0,
								hwnd = IntPtr.Zero,
								lpParameters = paramters,
								lpDirectory = invokeDirectory,
								lpVerb = (IntPtr)(id - 1),
								nShow = 1, // SW_SHOWNORMAL
								dwHotKey = 0,
								hIcon = IntPtr.Zero
							};
							menu.InvokeCommand(cmi);
							// 释放统一由 contextMenu.Closed 事件处理：
							// 这里若提前 DestroyMenu/ReleaseComObject，菜单关闭时 Closed 会二次释放（InvalidComObjectException）
						});
					}
				}

				// 图标
				if (mii.hbmpItem != IntPtr.Zero && !Enum.IsDefined(typeof(HBitmapHMenu), mii.hbmpItem.ToInt64())) {
					item.Icon = IconHelper.HBitmap2BitmapSource(mii.hbmpItem);
				}

				// 子菜单
				if (mii.hSubMenu != IntPtr.Zero) {
					try {
						// WM_INITMENUPOPUP弹出
						(menu as IContextMenu2)?.HandleMenuMsg(279u, mii.hSubMenu, new IntPtr(i));
					} catch {
						// Only for dynamic/owner drawn? (open with, etc)
					}
					// v1.4.3（QA-1 修复）：递归必须透传 onNewFolderCommand——shell 背景菜单的"新建"
					// 是 popup 子菜单（GetMenuItemID=0xFFFFFFFF），"文件夹"叶子项只在递归帧中枚举，
					// 递归帧丢参（默认 null）会让该叶子回落到原生 InvokeCommand，主场景修复失效
					EnumerateContextMenu(item.Items, menu, mii.hSubMenu, typeStrBuf, ref mii, paramters, invokeDirectory, onNewFolderCommand);
				}
				collection.Add(item);
				break;
			}
			case MenuItemType.Separator:
				collection.Add(new Separator());
				break;
			}
		}
	}

	/// <summary>
	/// v1.4.3：判断菜单项是否为 shell 背景菜单的"新建 → 文件夹"命令。
	/// 主要判据：规范动词 CMDSTR_NEWFOLDER（"NewFolder"，语言无关）——GetCommandString
	/// 先取宽字符动词、失败再取 ANSI 动词各试一次；
	/// 兜底判据：个别实现不支持 GetCommandString 时按表头文案匹配（中文/英文系统文案）。
	/// 仅在宿主显式挂接"新建文件夹拦截"（onNewFolderCommand != null）的背景菜单中调用，
	/// 误判面收敛于背景菜单的"文件夹"项
	/// v1.4.7（PF-022）：改为**先按表头粗筛**（中文"文件夹"/英文"Folder"），未命中直接返回 false；
	/// 仅命中才调 GetCommandString 复核。原实现对每个有效 ID 的菜单项无条件做 1~2 次
	/// GetCommandString（VerbW + VerbA）COM 调用——背景菜单每次右键约 10~30 次冗余 COM 往返。
	/// 粗筛只影响"何时问 verb"，最终判定仍保留 v1.4.3 的兜底语义（表头命中即拦截）。
	/// </summary>
	private static bool IsShellNewFolderCommand(IContextMenu menu, uint id, string? header) {
		if (header is not ("文件夹" or "Folder")) {
			return false;
		}
		foreach (var flags in new[] { GCS.VerbW, GCS.VerbA }) {
			try {
				var verb = new StringBuilder(64);
				if (menu.GetCommandString((int)(id - 1), flags, 0, verb, verb.Capacity) == 0  // S_OK
					&& verb.ToString().Equals("NewFolder", StringComparison.OrdinalIgnoreCase)) {
					return true;
				}
			} catch {
				// 动词查询失败：继续尝试下一形式
			}
		}
		// v1.4.3 的既定兜底：表头文案命中（中文"文件夹"/英文"Folder"）
		return true;
	}
	// ReSharper restore InconsistentNaming
	// ReSharper restore IdentifierTypo
	// ReSharper restore StringLiteralTypo
	// ReSharper restore UnusedMember.Global
	// ReSharper restore FieldCanBeMadeReadOnly.Global
	// ReSharper restore UnusedType.Global
}
