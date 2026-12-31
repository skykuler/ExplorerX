#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ExplorerX.Shell32;

/// <summary>
/// Windows 预览处理器（IPreviewHandler）互操作。
/// 这是资源管理器"预览窗格"所用的官方机制：
/// 按文件扩展名在注册表中查找其预览处理器 CLSID，创建并宿主动预览窗口，
/// 因此支持的类型取决于系统已安装的预览处理器（图片、文本、Office、PDF、音视频等）。
/// 参考：https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-ipreviewhandler
/// </summary>
internal static class PreviewHandlerInterop {
	/// <summary>IPreviewHandler 的接口 ID（用于在注册表 ShellEx 下查找预览处理器）</summary>
	public static readonly Guid IID_IPreviewHandler = new("8895b1c6-b41f-4c1c-a562-0d564250836f");

	private const int S_OK = 0;

	[StructLayout(LayoutKind.Sequential)]
	public struct RECT {
		public int Left, Top, Right, Bottom;
		public int Width => Right - Left;
		public int Height => Bottom - Top;
	}

	/// <summary>Win32 消息结构（供预览处理器的 TranslateAccelerator 使用）</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct MSG {
		public IntPtr hwnd;
		public uint message;
		public IntPtr wParam;
		public IntPtr lParam;
		public uint time;
		public int ptX;
		public int ptY;
	}

	[ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	public interface IPreviewHandler {
		[PreserveSig] int SetWindow(IntPtr hwnd, ref RECT prc);
		[PreserveSig] int SetRect(ref RECT prc);
		[PreserveSig] int DoPreview();
		[PreserveSig] int Unload();
		[PreserveSig] int SetFocus();
		[PreserveSig] int QueryFocus(out IntPtr phwnd);
		[PreserveSig] int TranslateAccelerator(ref MSG pmsg);
	}

	// ★ v1.2.15 重大修复：以下三个初始化接口的 IID 曾整体错位一格（v1.2.14 及更早），
	//   导致预览功能全线失效。失败链条：
	//   ① QI(IInitializeWithFile) 去查一个不存在的 IID → 失败/挂起；
	//   ② 换 QI(IInitializeWithItem) 查到的 b7d14566 实为 IInitializeWithFile 的 IID → "成功"；
	//   ③ 于是用 IShellItem 参数调用一个期望 LPCWSTR 的方法 → 服务端把野指针当字符串解析；
	//   ④ 跨进程处理器（WPS）不崩溃但内部状态损坏 → 只建外壳窗口、内容不渲染（用户看到的"空白"）；
	//      进程内处理器（TXT Previewer）直接访问违规 → 闪退。
	//   正确值以 MSDN shobjidl.h 为准，与 Windows SDK 头文件一致。
	[ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	public interface IInitializeWithFile {
		[PreserveSig] int Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode);
	}

	[ComImport, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	public interface IInitializeWithItem {
		// 参数用 object 接收 IShellItem（后者为 internal 类型，COM 互操作仍按接口调度）
		[PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] object psi, uint grfMode);
	}

	[ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	public interface IInitializeWithStream {
		[PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] IStream pstream, uint grfMode);
	}

	// 已删除本文件内重复定义的 IPersist 接口（原第 67-70 行）：
	// ① 与 Shell32/IPersist.cs 中的同名接口（相同 Guid、同命名空间 ExplorerX.Shell32）重复，
	//    会产生 CS0101（命名空间已包含定义）导致整个项目编译失败；
	// ② 本文件任何位置都没有引用它——TryInitialize 的探测链用的是 ComTypes.IPersistFile，
	//    与它无关。保留 IPersist.cs 中的定义（IPersistFile/IPersistIDList 都继承它）。

	// 已删除无 [ComImport]/[Guid]/[InterfaceType] 的 IPersistStream 接口声明：
	// 缺少这些特性的接口不是真正的 COM 接口，`handler is IPersistStream` 恒为 false 属死代码

	[DllImport("ole32.dll", PreserveSig = true)]
	private static extern int CoCreateInstance(
		[In] ref Guid rclsid, [MarshalAs(UnmanagedType.IUnknown)] object? pUnkOuter, uint dwClsContext,
		[In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);

	// 已删除未使用的 CoInitializeEx / CoUninitialize 声明（宿主进程的 COM 套间由 WPF 初始化，无需自行调用）

	/// <summary>
	/// 从注册表查询指定扩展名的预览处理器 CLSID。
	/// v1.2.14：查找链补全为 4 级（v1.2.13 只查扩展名直挂一处，本机绝大多数类型查不到）：
	///   1. HKCR\&lt;扩展名&gt;\ShellEx\{8895b1c6-...}（扩展名直挂，如 Office 文档）
	///   2. HKCR\&lt;ProgID&gt;\ShellEx\{8895b1c6-...}（ProgID 挂载；ProgID 优先取用户默认程序 UserChoice）
	///   3. HKCR\SystemFileAssociations\&lt;扩展名&gt;\ShellEx\{8895b1c6-...}（系统级文件关联）
	///   4. 内置映射表兜底：本机 PreviewHandlers 清单在册的系统处理器，按类型直接给出 CLSID
	///      （纯净 Windows 中 .txt 等类型的关联不落在注册表 ShellEx 键上，资源管理器走内置逻辑；
	///       第三方程序接管默认程序后 ProgID 也不带预览注册——此表保证常见类型始终可预览）
	/// 查询结果按扩展名缓存（注册表内容运行期不变，避免每次选中重复 IO）。
	/// 查不到时记 [Preview] Miss 日志（v1.2.13 此处静默 return，无法诊断"预览全灭"类问题）。
	/// </summary>
	private static Guid? FindPreviewHandlerClsid(string extension) {
		if (string.IsNullOrEmpty(extension)) {
			return null;
		}
		// v1.4.7（F-009）：扩展名先归一化小写——Windows 文件扩展名语义大小写不敏感，
		// 但 BuiltinPreviewHandlers 字典（及 ClsidCache 键）是区分大小写的：
		// README.TXT 等大写扩展名在第④级内置兜底表 ordinal miss → 内置预览失效
		extension = extension.ToLowerInvariant();
		// 缓存命中（含"确认不存在"的 null 结果，同样缓存避免重复扫描注册表）
		lock (ClsidCache) {
			if (ClsidCache.TryGetValue(extension, out var cached)) {
				return cached;
			}
		}

		var clsid = FindPreviewHandlerClsidCore(extension);

		lock (ClsidCache) {
			ClsidCache[extension] = clsid;
		}
		if (clsid == null) {
			// 消灭静默失败：查不到处理器必须留下痕迹，否则"预览全灭"无从诊断
			App.Log("[Preview] Miss 无预览处理器 ext=" + extension);
		}
		return clsid;
	}

	/// <summary>扩展名 → CLSID 查询结果缓存（null 亦缓存，表示确认无处理器）</summary>
	private static readonly System.Collections.Generic.Dictionary<string, Guid?> ClsidCache = new();

	private static Guid? FindPreviewHandlerClsidCore(string extension) {
		// ① 扩展名直挂
		if (TryReadShellExClsid(extension, out var direct)) {
			return direct;
		}
		// ② ProgID 挂载（UserChoice 优先，其次 .ext 默认值指向的 ProgID）
		foreach (var progid in GetProgIds(extension)) {
			if (TryReadShellExClsid(progid, out var viaProgId)) {
				return viaProgId;
			}
		}
		// ③ SystemFileAssociations
		if (TryReadShellExClsid(@"SystemFileAssociations\" + extension, out var viaSfa)) {
			return viaSfa;
		}
		// ④ 内置映射表兜底（最小集：本机 HKLM PreviewHandlers 清单实测在册的系统处理器）
		if (BuiltinPreviewHandlers.TryGetValue(extension, out var builtin)) {
			return builtin;
		}
		return null;
	}

	/// <summary>
	/// 读取指定键路径下 ShellEx\{预览处理器} 的默认值并解析为 CLSID。
	/// </summary>
	private static bool TryReadShellExClsid(string keyName, out Guid clsid) {
		clsid = Guid.Empty;
		try {
			using var extKey = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(keyName);
			using var shellExKey = extKey?.OpenSubKey(@"ShellEx\{" + IID_IPreviewHandler.ToString("D") + "}");
			if (shellExKey?.GetValue(null) is string clsidStr && Guid.TryParse(clsidStr.Trim('{', '}'), out clsid)) {
				return true;
			}
		} catch {
			// 注册表访问异常（权限/损坏键）：按"该级无注册"处理，继续下一级
		}
		return false;
	}

	/// <summary>
	/// 获取扩展名可能关联的 ProgID（按优先级）：
	/// 1. 用户默认程序（HKCU\...\FileExts\&lt;ext&gt;\UserChoice\ProgId）
	/// 2. 扩展名默认值指向的 ProgID（HKCR\&lt;ext&gt; 默认值）
	/// </summary>
	private static System.Collections.Generic.IEnumerable<string> GetProgIds(string extension) {
		// UserChoice：用户在"设置→默认应用"选择的程序（第三方接管后通常是它）
		var uc = ReadDefaultValue(Microsoft.Win32.Registry.CurrentUser,
			@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + extension + @"\UserChoice", "ProgId");
		if (!string.IsNullOrEmpty(uc)) {
			yield return uc!;
		}
		// 扩展名默认值
		var def = ReadDefaultValue(Microsoft.Win32.Registry.ClassesRoot, extension, null);
		if (!string.IsNullOrEmpty(def)) {
			yield return def!;
		}
	}

	private static string? ReadDefaultValue(Microsoft.Win32.RegistryKey root, string path, string? valueName) {
		try {
			using var key = root.OpenSubKey(path);
			return key?.GetValue(valueName) as string;
		} catch {
			return null;
		}
	}

	/// <summary>
	/// 内置预览处理器映射表（最小集，用户确认 2026-10-15；v1.2.15 补充 pdf）。
	/// 全部取自本机 HKLM\...\PreviewHandlers 实测在册项，且 CLSID 在 HKCR\CLSID 下有服务器注册：
	///   txt 系  → Windows TXT Previewer（进程内，快）
	///   rtf     → Windows RTF Previewer
	///   html 系 → CLSID_PreviewHtml（IE/WebView 实现）
	///   pdf     → Microsoft PDF Previewer（v1.2.15 新增：本机 .pdf 三级查找链全未注册——
	///             HKCR\.pdf 默认值被 WPS 占用为 KWPS.PDF.9 且不带预览注册，无兜底则必然 Miss）
	/// 覆盖同名衍生扩展（.log/.ini/.cfg 按文本本质归入 txt 系；.mht 归入 html 系）。
	/// 注（v1.2.19 注释修正）：.svg 无系统预览处理器条目，其预览由 P2 缩略图 / P3 内置矢量渲染兜底。
	/// 注意：CLSID 注册与否由系统决定，TryCreate 失败会自然降级到 P2 缩略图通道。
	/// </summary>
	private static readonly System.Collections.Generic.Dictionary<string, Guid> BuiltinPreviewHandlers = new() {
		// txt 系（Windows TXT Previewer {1531d583-8375-4d3f-b5fb-d23bbd169f22}）
		[".txt"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".log"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".ini"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".cfg"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".bat"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".ps1"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".cs"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".xml"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		[".json"] = new Guid("1531d583-8375-4d3f-b5fb-d23bbd169f22"),
		// rtf（Windows RTF Previewer {a42c2ccb-67d3-46fa-abe6-7d2f3488c7a3}）
		[".rtf"] = new Guid("a42c2ccb-67d3-46fa-abe6-7d2f3488c7a3"),
		// html 系（CLSID_PreviewHtml {f8b8412b-dea3-4130-b36c-5e8be73106ac}）
		[".html"] = new Guid("f8b8412b-dea3-4130-b36c-5e8be73106ac"),
		[".htm"] = new Guid("f8b8412b-dea3-4130-b36c-5e8be73106ac"),
		[".mht"] = new Guid("f8b8412b-dea3-4130-b36c-5e8be73106ac"),
		// pdf（Microsoft PDF Previewer {3A84F9C2-6164-485C-A7D9-4B27F8AC009E}，v1.2.15 新增）
		[".pdf"] = new Guid("3A84F9C2-6164-485C-A7D9-4B27F8AC009E"),
	};

	/// <summary>
	/// 为指定文件创建预览处理器实例。返回 null 表示系统没有该类型的预览处理器。
	/// </summary>
	/// <param name="fullPath">文件完整路径</param>
	/// <param name="handler">创建成功的预览处理器</param>
	public static bool TryCreate(string fullPath, out IPreviewHandler? handler) {
		handler = null;
		var extension = System.IO.Path.GetExtension(fullPath);
		if (string.IsNullOrEmpty(extension)) {
			return false;
		}
		var clsid = FindPreviewHandlerClsid(extension);
		if (clsid == null) {
			return false;
		}

		object? comObject = null;
		try {
			var iid = IID_IPreviewHandler;
			var clsidValue = clsid.Value;   // ref 不能用于属性，先取到局部变量
			// 第一次：INPROC|LOCAL 组合。多数处理器在此成功（如 Edge PDF 预览器）。
			var hr = CoCreateInstance(ref clsidValue, null, CLSCTX_INPROC_SERVER | CLSCTX_LOCAL_SERVER, ref iid, out comObject);
			if (hr != S_OK || comObject == null) {
				// 组合失败时 COM 不会自动回退到 LocalServer32——必须单独重试。
				// 实测场景：WPS 预览处理器在 64 位注册表视图的 InprocServer32 指向的 DLL
				// 不提供该类工厂（CLASS_E_CLASSNOTAVAILABLE 0x80040111），组合调用整体失败；
				// 而可用的实现注册在 LocalServer32（wps.exe /Preview），单独请求 LOCAL_SERVER 即可激活。
				App.Log("[Preview] 组合激活失败 hr=0x" + hr.ToString("X8") + "，单独重试 LOCAL_SERVER（" + System.IO.Path.GetFileName(fullPath) + "）");
				hr = CoCreateInstance(ref clsidValue, null, CLSCTX_LOCAL_SERVER, ref iid, out comObject);
				if (hr != S_OK || comObject == null) {
					App.Log("[Preview] LOCAL_SERVER 重试亦失败 hr=0x" + hr.ToString("X8") + "（" + System.IO.Path.GetFileName(fullPath) + "）");
					return false;
				}
			}
			handler = comObject as IPreviewHandler;
			if (handler == null) {
				// 转换失败也必须释放：原先直接 return 会让 COM 对象存活到 GC（可能已加载 DLL/占用资源）
				// v1.2.15：补日志——v1.2.14 此处静默返回，是"预览空白"无法诊断的盲点之一
				App.Log("[Preview] 处理器对象不支持 IPreviewHandler 接口（" + System.IO.Path.GetFileName(fullPath) + "）");
				Marshal.ReleaseComObject(comObject);
				return false;
			}
			// 初始化：按处理器支持的接口依次尝试（File → Item → Stream → PersistFile）
			if (!TryInitialize(handler, fullPath)) {
				Marshal.ReleaseComObject(handler);
				handler = null;
				return false;
			}
			return true;
		} catch (Exception ex) {
			// v1.3.5（P2 修复）：本文件其余 catch 都带 App.Log（"消灭静默失败"是该文件的既定策略），
			// 唯独总入口全吞 —— 代理/安全软件环境下 CoCreateInstance 抛 COMException 时
			// 预览会静默降级为缩略图，日志无痕、无从排查
			App.Log("[Preview] 创建预览处理器异常: " + ex);
			if (comObject != null) {
				try { Marshal.ReleaseComObject(comObject); } catch { }
			}
			handler = null;
			return false;
		}
	}

	private const uint CLSCTX_INPROC_SERVER = 0x1;
	private const uint CLSCTX_LOCAL_SERVER = 0x4;
	private const uint STGM_READ = 0x0;

	/// <summary>
	/// 按处理器支持的接口依次尝试初始化（File → Item → Stream → PersistFile）。
	///
	/// v1.2.1 修复：原实现是"互斥返回"——第一个匹配的接口失败即 return false，
	/// 后续接口永远不会被尝试；但处理器可能同时支持多个初始化接口，
	/// 首个接口失败（如 IInitializeWithFile 对某类路径不适用）时会被误判为"无法预览"。
	/// 现改为：任一接口成功即返回 true；失败则落入下一分支继续尝试；全部失败才返回 false。
	/// （Windows 资源管理器自身即采用这种依次尝试策略）
	/// </summary>
	private static bool TryInitialize(object handler, string fullPath) {
		// IInitializeWithFile
		if (handler is IInitializeWithFile initFile) {
			if (initFile.Initialize(fullPath, STGM_READ) == S_OK) {
				return true;
			}
			// 失败：继续尝试后续接口（不 return）
		}
		// IInitializeWithItem
		if (handler is IInitializeWithItem initItem) {
			IShellItem? item = null;
			try {
				var hr = Shell32Interop.SHCreateItemFromParsingName(fullPath, null, Shell32Interop.GUID_IShellItem, out item);
				if (hr == 0 && item != null && initItem.Initialize(item, STGM_READ) == S_OK) {
					return true;
				}
				// 失败：继续尝试后续接口
			} catch {
				// 异常视为该接口初始化失败：继续尝试后续接口
			} finally {
				// 必须释放：不释放会让 shell 项对象存活到 GC（持有文件引用）
				if (item != null) {
					try { Marshal.ReleaseComObject(item); } catch { }
				}
			}
		}
		// IInitializeWithStream：自行打开文件流
		if (handler is IInitializeWithStream initStream) {
			IStream? stream = null;
			try {
				var hr = SHCreateStreamOnFileEx(fullPath, STGM_READ, 0, false, null, out stream);
				if (hr == 0 && stream != null && initStream.Initialize(stream, STGM_READ) == S_OK) {
					return true;
				}
			} catch {
				// 继续尝试后续接口
			} finally {
				// 必须释放：该流持有打开的文件句柄，不释放会让文件在预览后仍被占用
				// （表现为预览过的文件无法删除/重命名），直到 GC 终结器偶然回收。
				// Initialize 成功后处理器已自行 AddRef，这里释放不影响其使用。
				if (stream != null) {
					try { Marshal.ReleaseComObject(stream); } catch { }
				}
			}
		}
		// IPersistFile：部分旧处理器通过它加载
		// v1.2.4（B3-01）：Load 声明带 [PreserveSig]（IPersist.cs:20），失败返回负 HRESULT 而
		// 不抛异常——原"try{Load; return true;}catch{}"恒返回 true，初始化失败被误判成功。
		// 改为检查 HRESULT：S_OK 才算成功，失败（含最后一个接口）落入返回 false
		if (handler is IPersistFile persistFile) {
			try {
				if (persistFile.Load(fullPath, STGM_READ) == S_OK) {
					return true;
				}
			} catch {
				// 防御：若未来 Load 声明被改回非 PreserveSig，此处仍兜底
			}
		}
		// v1.2.15：四个初始化接口全部失败必须留下痕迹——v1.2.14 此处静默 return false，
		// 与"每步都看似成功"的日志叠加，使预览空白无从诊断（本次 IID 事故即因此拖延定位）
		App.Log("[Preview] 初始化全部接口均失败（" + System.IO.Path.GetFileName(fullPath) + "）");
		return false;
	}

	public static void Unload(IPreviewHandler handler) {
		try { handler.Unload(); } catch { }
		// v1.2.18：不再调用 Marshal.ReleaseComObject 强制释放 RCW。
		// 原因：Unload() 之后预览器进程（如 WPS）仍可能有异步清理/回调，
		// 强制断开 RCW 会让后续（重入或 GC 路径）的调用落到已释放的连接上；
		// 实测该组合在"预览频繁切换"后触发 CLR 内部错误 0xc0000005
		// （Windows 事件日志 .NET Runtime 1023，多版本同地址）。
		// Unload() 已让预览器释放其窗口与文件资源；RCW 交给 GC 回收是安全的。
	}

	[DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
	private static extern int SHCreateStreamOnFileEx(
		string pszFile, uint grfMode, uint dwAttributes, bool fCreate,
		IStream? pstmTemplate, out IStream? ppstm);
}
