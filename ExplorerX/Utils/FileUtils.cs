using ExplorerX.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using ExplorerX.Shell32;
using System.Threading;
using System.Threading.Tasks;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Services;
using ExplorerX.Views.Controls;
using HandyControl.Data;
using FileAttribute = ExplorerX.Shell32.FileAttribute;

namespace ExplorerX.Utils;
internal static class FileUtils {
	private static readonly Dictionary<string, string> CachedDescriptions = new();

	private static readonly HashSet<string> ProhibitedFileNames = new() {
		"con",
		"prn",
		"aux",
		"nul",
		"com1",
		"com2",
		"com3",
		"com4",
		"com5",
		"com6",
		"com7",
		"com8",
		"com9",
		"lpt1",
		"lpt2",
		"lpt3",
		"lpt4",
		"lpt5",
		"lpt6",
		"lpt7",
		"lpt8",
		"lpt9"
	};

	public static Func<string, OperationResult<bool>> FileNameVerifyFunc { get; }

	public static Func<string, OperationResult<bool>> FileNameVerifyFuncNoMsg { get; }

	static FileUtils() {
		FileNameVerifyFunc = static fileName => new OperationResult<bool>(!IsProhibitedFileName(fileName, out var msg)) {
			Message = msg
		};
		FileNameVerifyFuncNoMsg = fileName => new OperationResult<bool>(!IsProhibitedFileName(fileName, out _));
	}

	/// <summary>
	/// 可执行文件扩展名（忽略大小写，Windows 文件名不区分大小写）
	/// </summary>
	private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase) {
		".exe", ".com", ".cmd", ".bat"
	};

	/// <summary>
	/// 可编辑文本文件扩展名（忽略大小写）
	/// </summary>
	private static readonly HashSet<string> EditableExtensions = new(StringComparer.OrdinalIgnoreCase) {
		".txt", ".log", ".ini", ".inf", ".cmd", ".bat", ".ps1"
	};

	/// <summary>
	/// 是否为可执行文件
	/// </summary>
	/// <param name="filePath"></param>
	/// <returns></returns>
	public static bool IsExecutable(string filePath) {
		// 原实现按"长度 > 7 + 大小写敏感后缀"判断：短路径（如 "a.exe"、"C:\a.bat"）漏判，
		// ".EXE" 等大写后缀也漏判。改按扩展名 + OrdinalIgnoreCase 比较
		// （GetExtension 对 null 路径返回 null，兜底为空串避免 HashSet.Contains(null) 抛异常）
		return ExecutableExtensions.Contains(Path.GetExtension(filePath) ?? string.Empty);
	}

	/// <summary>
	/// 是否为可编辑文本文件
	/// </summary>
	/// <param name="filePath"></param>
	/// <returns></returns>
	public static bool IsEditable(string filePath) {
		// 同上：扩展名比较而非魔数长度 + 大小写敏感匹配
		return EditableExtensions.Contains(Path.GetExtension(filePath) ?? string.Empty);
	}

	/// <summary>
	/// 判断是否是非法的文件名，传入的是文件名
	/// </summary>
	/// <param name="fileName"></param>
	/// <param name="msg">错误信息</param>
	/// <returns></returns>
	public static bool IsProhibitedFileName(string? fileName, out string? msg) {
		if (fileName == null) {
			msg = "#ProhibitedFileNameErrorNotEmpty".L();
			return true;
		}
		fileName = fileName.Trim();
		if (fileName == string.Empty) {
			msg = "#ProhibitedFileNameErrorNotEmpty".L();
			return true;
		}
		if (fileName[^1] == '.') {
			msg = "#ProhibitedFileNameErrorEndWithDot".L();
			return true;
		}
		// Windows reserves device names even when followed by an extension (for example CON.txt).
		if (ProhibitedFileNames.Contains(fileName.Split('.')[0].ToLowerInvariant())) {
			msg = "#ProhibitedFileNameErrorSpecialName".L();
			return true;
		}
		// v1.2.9：B4A-23 —— 追加控制字符（0x00-0x1F）判定：NTFS 允许写入但 Explorer/多数程序无法正常显示与处理
		if (fileName.Any(c => c < ' ' || c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|')) {
			msg = "#ProhibitedFileNameErrorSpecialChar".L();
			return true;
		}
		msg = null;
		return false;
	}

	/// <summary>
	/// 打开 zip 时用于解码"无 UTF-8 标志"条目名的回退编码（GBK）。
	/// v1.2.9：B4A-48 —— 统一常量：ZipItem / FolderOnlyItem 等 zip 打开点共用（原实现分散硬编码 gbk/gb2312）。
	/// 机制（.NET 6 System.IO.Compression 实验验证）：条目带 UTF-8 标志（GPB11）时 ZipArchive 总是按 UTF-8 解码、
	/// 忽略此参数；仅无标志条目才回退到此编码。中文 Windows 的压缩工具默认以系统 ANSI（GBK）写无标志条目，
	/// 故 GBK 是现状下的最优回退。延迟初始化（对齐 NameGroupingConverter 的既有模式）：避免静态字段初始化
	/// 早于 CodePagesEncodingProvider 注册（App 启动时注册）导致 GetEncoding 抛异常
	/// </summary>
	public static Encoding ZipEntryEncoding => zipEntryEncoding ??= Encoding.GetEncoding("gbk");

	private static Encoding? zipEntryEncoding;

	private static readonly string[] SizeSuffixes = { "bytes", "KB", "MB", "GB", "TB", "PB", "EB", "ZB", "YB" };

	/// <summary>
	/// 将bytes单位的数字格式化成更易读的形式
	/// </summary>
	/// <param name="sizeInBytes"></param>
	/// <returns></returns>
	public static string FormatByteSize(long sizeInBytes) {
		switch (sizeInBytes) {
		case < 0:
			return string.Empty;
		case 0:
			return "0 byte";
		case 1:
			return "1 byte";
		default:
			var mag = (int)Math.Log(sizeInBytes, 1024);

			// 1L << (mag * 10) == 2 ^ (10 * mag) 
			// [i.e. the number of bytes in the unit corresponding to mag]
			var adjustedSize = (double)sizeInBytes / (1L << (mag * 10));

			// make adjustment when the value is large enough that
			// it would round up to 1000 or more
			if (Math.Round(adjustedSize, 1) >= 1000) {
				mag += 1;
				adjustedSize /= 1024;
			}

			// v1.2.9：B4A-69 —— 数字格式显式指定 InvariantCulture：单位后缀（bytes/KB/…）为英文硬编码，
			// 若数字部分随 CurrentCulture（如德语区逗号小数点）会出现 "1.234,5 KB" 的混排；统一为 "1,234.5 KB"
			return $"{adjustedSize.ToString("n1", CultureInfo.InvariantCulture)} {SizeSuffixes[mag]}";
		}
	}

	/// <summary>
	/// 寻找文件的位置，例如传入cmd就会返回C:\Windows\System32\cmd.exe
	/// <para>
	/// 注意：未命中已知路径时会同步启动 where.exe 并阻塞读取输出（约 50-300ms），
	/// 调用方应放到后台线程执行，UI 线程直接调用会冻结界面。
	/// FileTabViewModel.LoadDirectoryCoreAsync 已将该调用移至后台线程。
	/// </para>
	/// </summary>
	/// <param name="fileName"></param>
	/// <returns></returns>
	public static string? FindFileLocation(string? fileName) {
		if (fileName == null) {
			return null;
		}
		if (File.Exists(fileName)) {
			return fileName;
		}
		// using 释放 Process 句柄：原实现不释放，每次未命中都会泄漏一个进程句柄
		using var where = Process.Start(new ProcessStartInfo("where", fileName) {
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			UseShellExecute = false
		});
		if (where != null) {
			while (true) {
				var location = where.StandardOutput.ReadLine();
				if (location == null) {
					return null;
				}
				if (File.Exists(location)) {
					return location;
				}
			}
		}
		return null;
	}

	/// <summary>
	/// 根据拓展名获取文件类型的描述
	/// </summary>
	/// <param name="extension"></param>
	/// <returns></returns>
	public static string? GetFileTypeDescription(string extension) {
		if (string.IsNullOrEmpty(extension)) {
			return null;
		}
		// v1.4.7（PF-009）：扩展名归一化用 ToLowerInvariant——文化敏感 ToLower 在 tr-TR 下
		// 把 "I" 变小写无点 "ı"（.ICO → .ıco），缓存键/匹配判断全部错位
		extension = extension.ToLowerInvariant();
		lock (CachedDescriptions) {
			if (CachedDescriptions.TryGetValue(extension, out var desc)) {
				return desc;
			}
		}

		var shFileInfo = new ShFileInfo();
		// 用 lock 替代 Monitor.Enter/Exit：SHGetFileInfo 抛异常时锁也不会泄漏（死锁修复）
		lock (Shell32Interop.ShellLock) {
			var res = Shell32Interop.SHGetFileInfo(extension, FileAttribute.Normal, ref shFileInfo, Marshal.SizeOf(shFileInfo), SHGFI.UseFileAttributes | SHGFI.TypeName);
			// 返回 DWORD_PTR：失败为 0，判断用 == IntPtr.Zero
			if (res == IntPtr.Zero || shFileInfo.szTypeName == null) {
				Trace.WriteLine($"无法获取 {extension} 的描述，Res: {res}");
				return null;
			}
		}

		lock (CachedDescriptions) {
			CachedDescriptions[extension] = shFileInfo.szTypeName;
		}
		return shFileInfo.szTypeName;
	}

	/// <summary>
	/// 枚举<see cref="destPath"/>，获取一个不重名的文件名
	/// </summary>
	/// <para>例如fileName为2.txt，文件夹里有2.txt, 2 (1).txt，那么就返回2 (2).txt</para>
	/// <param name="destPath"></param>
	/// <param name="fileName"></param>
	/// <returns></returns>
	public static string GetNewFileName(string destPath, string fileName) {
		// v1.4.7（PF-025）：改为存在性探测（File.Exists/Directory.Exists）递增候选名——
		// 原实现把整个目录的全部条目枚举进 HashSet（2 万项目录 ≈ 2 万次 Path.GetFileName 分配 +
		// 目录枚举 ≈ 20–60ms UI 冻结，网络盘更甚；每次"新建"都要付一次）。
		// 探测法典型 1–3 次 stat 即命中即停（O(1)），语义等价：
		// 同时判文件与文件夹（原注释要求），NTFS/Windows 文件系统本身大小写不敏感（"New" 与 "new" 同名）
		var extension = Path.GetExtension(fileName);
		var nameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
		var newFileName = fileName;
		var sameNameCount = 0;
		while (File.Exists(Path.Combine(destPath, newFileName)) || Directory.Exists(Path.Combine(destPath, newFileName))) {
			newFileName = $"{nameWithoutExtension} ({++sameNameCount}){extension}";
		}
		return newFileName;
	}

	/// <summary>
	/// 获取.lnk文件的目标位置，如果错误返回null
	/// </summary>
	/// <param name="shortcutPath"></param>
	/// <returns></returns>
	public static string? GetShortcutTargetPath(string shortcutPath) {
		try {
			return Shell32Interop.GetLnkTargetPath(shortcutPath);
		} catch {
			return null;
		}
	}

	/// <summary>
	/// 获取一个文件的父目录的路径，如果是.lnk文件就获取目标位置
	/// </summary>
	/// <param name="filePath"></param>
	/// <returns></returns>
	public static string? GetFileLocation(string filePath) {
		if (filePath.Length <= 3) {
			return null;
		}
		// v1.2.9：B4A-21 —— 后缀比较忽略大小写：原判 "== .lnk" 大小写敏感，".LNK" 会被当普通文件处理，
		// "打开文件位置"跳到快捷方式自身目录而非目标目录
		if (filePath[^4..].Equals(".lnk", StringComparison.OrdinalIgnoreCase)) {
			return Path.GetDirectoryName(GetShortcutTargetPath(filePath));
		}
		return Path.GetDirectoryName(filePath);
	}

	/// <summary>
	/// Shell文件操作
	/// </summary>
	/// <param name="type"></param>
	/// <param name="sourceFiles"></param>
	/// <param name="destinationFiles"></param>
	/// <returns>所有操作完成时为 true；用户取消或中止时为 false。</returns>
	/// <exception cref="ArgumentException"></exception>
	/// <exception cref="IOException"></exception>
	public static bool FileOperation(FileOpType type, IList<string> sourceFiles, IList<string>? destinationFiles = null) {
		if (sourceFiles is not { Count: > 0 }) {
			throw new ArgumentException("原文件个数不能为0");
		}
		if (type != FileOpType.Delete && (destinationFiles == null || sourceFiles.Count != destinationFiles.Count)) {
			throw new ArgumentException("原文件与目标文件个数不匹配");
		}
		var fFlags = FileOpFlags.NoConfirmMkdir | FileOpFlags.AllowUndo;
		if (sourceFiles.Count > 1) {
			fFlags |= FileOpFlags.MultiDestFiles;
		}
		switch (type) {
		case FileOpType.Delete:
			fFlags |= FileOpFlags.NoConformation;
			break;
		// v1.2.19（M7）：原 Copy 分支附加 RenameOnCollision（同名冲突静默自动改名）；
		// 现移除——复制冲突改为系统询问对话框（替换/跳过/取消），与 Move 的默认行为对齐，
		// 也与 Windows 资源管理器的交互一致
		}
		var fo = new ShFileOpStruct {
			fileOpType = type,
			pFrom = ParseFileList(sourceFiles),
			// 显式转 ushort：原生 fFlags 是 WORD（16 位）
			fFlags = (ushort)fFlags
		};
		if (type != FileOpType.Delete) {
			fo.pTo = ParseFileList(destinationFiles);
		}
		var result = Shell32Interop.SHFileOperation(fo);
		if (result is not 0 and not 1223) { // 1223: 用户取消了操作
			throw new IOException(GetErrorPrompting(result));
		}
		return result == 0 && !fo.fAnyOperationsAborted;
	}

	/// <summary>
	/// v1.2.19（M6）：为选中项生成唯一的 zip 目标路径（冲突时追加 " (n)" 序号，不覆盖已有文件）。
	/// 命名规则：单文件 → 文件名（去扩展名）；多文件/文件夹 → 当前目录名（与资源管理器直觉一致）。
	/// </summary>
	public static string BuildUniqueZipPath(string directory, IList<string> sources) {
		var baseName = sources.Count == 1 ? Path.GetFileNameWithoutExtension(sources[0]) : new DirectoryInfo(directory).Name;
		if (string.IsNullOrWhiteSpace(baseName)) {
			baseName = "Archive";
		}
		var candidate = Path.Combine(directory, baseName + ".zip");
		for (var i = 2; File.Exists(candidate) || Directory.Exists(candidate); i++) {
			candidate = Path.Combine(directory, $"{baseName} ({i}).zip");
		}
		return candidate;
	}

	/// <summary>
	/// v1.2.19（M6）：将多个文件/目录压缩为 zip（后台线程调用）。
	/// 目录递归添加，条目名保留相对目录结构；空目录写 "dir/" 目录条目。
	/// 失败时清理半成品 zip 后重抛（由调用方提示）。
	/// </summary>
	public static void CompressToZip(IList<string> sources, string zipPath) {
		if (sources.Count == 0 || sources.Any(source => !File.Exists(source) && !Directory.Exists(source))) {
			throw new FileNotFoundException("One or more files to compress no longer exist.");
		}
		var createdArchive = false;
		try {
			using var stream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
			createdArchive = true;
			using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false);
			foreach (var source in sources) {
				if (File.Exists(source)) {
					zip.CreateEntryFromFile(source, Path.GetFileName(source), CompressionLevel.Optimal);
				} else if (Directory.Exists(source)) {
					// ZIP entry names always use '/', including on Windows. Preserve every empty
					// subdirectory, not only the case where the entire source tree is empty.
					var normalizedSource = source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
					var baseDir = Path.GetDirectoryName(normalizedSource) ?? string.Empty;
					foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).Prepend(source)) {
						if (!Directory.EnumerateFileSystemEntries(directory).Any()) {
							zip.CreateEntry(Path.GetRelativePath(baseDir, directory).Replace('\\', '/') + "/", CompressionLevel.NoCompression);
						}
					}
					foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)) {
						zip.CreateEntryFromFile(file, Path.GetRelativePath(baseDir, file).Replace('\\', '/'), CompressionLevel.Optimal);
					}
				} else {
					throw new FileNotFoundException("File to compress no longer exists.", source);
				}
			}
		} catch {
			// Never remove an existing archive if CreateNew failed due to a name race.
			if (createdArchive) {
				try {
					File.Delete(zipPath);
				} catch {
					// Cleanup may fail if another process has opened the incomplete archive.
				}
			}
			throw;
		}
	}

	/// <summary>
	/// 处理拖放事件，返回受影响的文件列表
	/// </summary>
	/// <param name="content"></param>
	/// <param name="destPath"></param>
	/// <param name="type"></param>
	/// <exception cref="ArgumentNullException"></exception>
	public static async Task<string[]?> HandleDrop(DataObjectContent content, string destPath, DragDropEffects type) {
		if (content == null) {
			throw new ArgumentNullException(nameof(content));
		}
		if (destPath == null) {
			throw new ArgumentNullException(nameof(destPath));
		}
		if (content.Data == null) {
			return null;
		}
		Debug.Assert(type is DragDropEffects.Copy or DragDropEffects.Move or DragDropEffects.Link);
		// v1.2.9：B4A-22 —— 后缀比较忽略大小写：".EXE"/".LNK" 原被漏判，拖文件到程序/快捷方式上不触发"作为参数运行"
		if (destPath.Length > 4 && (destPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || destPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))) {  // 拖文件运行
			if (File.Exists(destPath) && content.Type == DataObjectType.FileDrop) {
				try {
					Process.Start(new ProcessStartInfo {
						FileName = destPath,
						// 逐项加引号：含空格的路径不能被拆成多个参数
						Arguments = string.Join(' ', ((string[])content.Data).Select(QuoteCommandLineArgument)),
						UseShellExecute = true
					});
					return new[] { destPath };
				} catch (Exception ex) {
					Service.Resolve<ILoggerService>().Exception(ex);
				}
			}
		} else {
			if (!Directory.Exists(destPath)) {
				destPath = Path.GetDirectoryName(destPath)!;
			}
			if (Directory.Exists(destPath)) {
				switch (content.Type) {
				case DataObjectType.FileDrop:
					var filePaths = (string[])content.Data;
					if (filePaths is { Length: > 0 }) {
						var destPaths = filePaths.Select(p => Path.Combine(destPath, Path.GetFileName(p))).ToArray();
						try {
							if (type == DragDropEffects.Link) {
								for (var i = 0; i < filePaths.Length; i++) {
									var lnkPath = destPaths[i];
									if (lnkPath.Length == 3) {  // 处理驱动器号这种特殊情况
										lnkPath = lnkPath + filePaths[i][0] + ".lnk";
									} else {
										lnkPath = Path.ChangeExtension(lnkPath, ".lnk");
									}
									Shell32Interop.CreateLnk(filePaths[i], lnkPath);
									destPaths[i] = lnkPath;
								}
							} else {
								if (!await Task.Run(() => FileOperation(type == DragDropEffects.Move ? FileOpType.Move : FileOpType.Copy, filePaths, destPaths))) {
									return null;
								}
							}
							return destPaths;
						} catch (Exception ex) {
							Service.Resolve<ILoggerService>().Exception(ex, false);
							ContentDialog.Error(ex.Message);
						}
					}
					break;
				case DataObjectType.Bitmap:
					break;
				case DataObjectType.Html:
				case DataObjectType.Text:
				case DataObjectType.UnicodeText:
					// v1.2.9：此三类的处理原为注释掉的 SaveDataObjectWindow 调用（该类已作为死代码删除 B4B-25），
					// 清理悬空引用注释；当前行为即"不处理"（与删除前一致）
					break;
				}
			}
		}
		return null;
	}

	/// <summary>
	/// 把一个路径包装成命令行参数（加引号）。
	/// 结尾的反斜杠必须翻倍转义：按 Windows 命令行解析规则，路径末尾的引号会被
	/// 它前面的反斜杠转义掉，导致路径被多带一个引号甚至吞掉后续参数（原实现只做简单加引号）；
	/// 规则：结尾连续 n 个反斜杠要写成 2n 个
	/// </summary>
	/// <remarks>
	/// internal 而非 private：其它需要自行拼接命令行的位置（如"用指定程序打开"）
	/// 也必须使用同一套转义规则，否则 `C:\` 这类以反斜杠结尾的路径会传错
	/// </remarks>
	internal static string QuoteCommandLineArgument(string path) {
		var trailingBackslashCount = 0;
		for (var i = path.Length - 1; i >= 0 && path[i] == '\\'; i--) {
			trailingBackslashCount++;
		}
		return trailingBackslashCount == 0
			? $"\"{path}\""
			: $"\"{path}{new string('\\', trailingBackslashCount)}\"";
	}

	private static string ParseFileList(IEnumerable<string>? files) {
		if (files == null) {
			return string.Empty;
		}
		var sb = new StringBuilder();
		foreach (var file in files) {
			sb.Append(Path.GetFullPath(file)).Append('\0');
		}
		return sb.Append('\0').ToString();
	}

	/// <summary>
	/// ms-help://MS.MSDNQTR.v90.chs/shellcc/platform/shell/reference/functions/shfileoperation.htm
	/// </summary>
	/// <param name="code"></param>
	/// <returns></returns>
	private static string GetErrorPrompting(int code) {
		return code switch {
			0 => "Success",
			0x74 => "The source is a root directory, which cannot be moved or renamed.",
			0x76 => "Security settings denied access to the source.",
			0x7C => "The path in the source or destination or both was invalid.",
			0x10000 => "An unspecified error occurred on the destination.",
			0x402 => "An unknown error occurred. This is typically due to an invalid path in the source or destination. This error does not occur on Windows Vista and later.",
			_ => Marshal.GetExceptionForHR(code)?.Message ?? $"Unknown error: {code}"
		};
	}

	/// <summary>
	/// 判断一个文件是否为文本文件
	/// </summary>
	/// <para> From: https://social.msdn.microsoft.com/Forums/vstudio/en-US/c177719a-4671-4435-aa4f-7a92852be6cc/how-can-i-determine-if-a-file-is-binary-or-text-in-c </para>
	/// <param name="encoding"></param>
	/// <param name="filePath"></param>
	/// <param name="windowSize"></param>
	/// <returns></returns>
	public static bool IsTextFile([NotNullWhen(true)] out Encoding? encoding, string filePath, int windowSize = 10240) {
		return IsTextFileCore(filePath, windowSize, out encoding, out _);
	}

	/// <summary>
	/// v1.4.7（PF-023）：一次打开同时完成"是否文本检测"与"读取前段文本内容"。
	/// 返回 true 时 <paramref name="content"/> 为按检测编码解码出的前 windowSize 个字符；
	/// 返回 false 表示非文本或打开失败（与 IsTextFile 语义一致，<paramref name="content"/> 为 null）。
	/// </summary>
	public static bool TryReadTextFile(string filePath, [NotNullWhen(true)] out Encoding? encoding, out string? content, int windowSize = 10240) {
		return IsTextFileCore(filePath, windowSize, out encoding, out content);
	}

	/// <summary>
	/// IsTextFile / TryReadTextFile 的共用核心（单次打开完成检测与解码）。
	/// </summary>
	private static bool IsTextFileCore(string filePath, int windowSize, [NotNullWhen(true)] out Encoding? encoding, out string? content) {
		content = null;
		FileStream fileStream;
		try {
			fileStream = File.OpenRead(filePath);
		} catch (Exception ex) {
			// v1.3.5（P2 修复）：原先"打不开（被占用/无权限/已删除）"与"确实是二进制文件"被混为一谈，
			// 调用方一律显示"无法预览"，故障无从定位。此处留一条日志以区分两种情形。
			Debug.WriteLine("[IsTextFile] 打开失败（按非文本处理）: " + filePath + " | " + ex.Message);
			encoding = null;
			return false;
		}

		var rawData = new byte[windowSize];
		var text = new char[windowSize];
		var isText = true;

		try {
			// Read raw bytes
			var rawLength = fileStream.Read(rawData, 0, rawData.Length);
			fileStream.Seek(0, SeekOrigin.Begin);

			// Detect encoding correctly (from Rick Strahl's blog)
			// http://www.west-wind.com/weblog/posts/2007/Nov/28/Detecting-Text-Encoding-for-StreamReader
			// 先按 BOM 判定
			// v1.4.7（F-003）：UTF-32 BOM 必须按 4 字节精确判定，且排在 UTF-16 之前——
			//   00 00 FE FF = UTF-32 BE（原误映射成小端 Encoding.UTF32 → 解码不匹配 → 判非文本）；
			//   FF FE 00 00 = UTF-32 LE（原先命中 2 字节的 FF FE 分支 → 误判 UTF-16LE → 预览乱码）
			var detected = rawData[0] switch {
				0x00 when rawLength >= 4 && rawData[1] == 0x00 && rawData[2] == 0xfe && rawData[3] == 0xff => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
				0xff when rawLength >= 4 && rawData[1] == 0xfe && rawData[2] == 0x00 && rawData[3] == 0x00 => new UTF32Encoding(bigEndian: false, byteOrderMark: true),
				// 0x2b when rawData[1] == 0x2f && rawData[2] == 0x76 => Encoding.UTF7,
				0xef when rawData[1] == 0xbb && rawData[2] == 0xbf => Encoding.UTF8,
				// FF FE = UTF-16LE，FE FF = UTF-16BE（原仅一个分支且把 BE 误标为 LE）
				0xff when rawData[1] == 0xfe => Encoding.Unicode,
				0xfe when rawData[1] == 0xff => Encoding.BigEndianUnicode,
				_ => null
			};
			if (detected == null) {
				// 无 BOM：先尝试 UTF-8 严格解码（非法序列会失败），失败则回退系统 ANSI（中文系统为 GBK）。
				// 原实现直接用 Encoding.Default（.NET Core 下为 UTF-8），
				// 导致无 BOM 的 GBK/ANSI 中文文本被误判为非文本文件（文本预览失效）
				if (TryStrictDecode(Encoding.UTF8, rawData, rawLength)) {
					detected = Encoding.UTF8;
				} else {
					var ansi = GetSystemAnsiEncoding();
					// v1.4.7（F-004）：ANSI 分支同样走严格解码——非法字节序列直接判非文本（二进制）。
					// 原实现仅 UTF-8 做严格解码，ANSI 靠"解码→回写比对"兜底。注意 CP936 还会把部分
					// 非法字节按码表映射成私用区字符（如 0xFF → U+F8F5，严格解码不报错、回写也一致），
					// 该情形由后续的"控制字符比例判定"（HasTooManyControlChars）兜底
					if (!TryStrictDecode(ansi, rawData, rawLength)) {
						encoding = ansi;
						return false;
					}
					detected = ansi;
				}
			}
			encoding = detected;

			// 用"检测到的编码"读取并回写比对：
			// 编码正确时字节应完全相同；二进制数据会因替换字符而不一致。
			// （原实现用 StreamReader 的默认编码读取，检测到 GBK 时读出的字符本身就是错的）
			int charsRead;
			using (var streamReader = new StreamReader(fileStream, detected, detectEncodingFromByteOrderMarks: false)) {
				charsRead = streamReader.Read(text, 0, text.Length);
			}

			// v1.4.7（F-004）：采样 + 控制字符比例判定——CP936 会把部分非法字节按码表映射成
			// 私用区字符（如 0xFF → U+F8F5，严格解码也不报错），仅靠"解码→回写比对"抓不住；
			// 已解码文本中不可打印控制字符占比过高即判为二进制
			if (HasTooManyControlChars(text, charsRead)) {
				return false;
			}

			// 读端 StreamReader 无论 detectEncodingFromByteOrderMarks 取值都会剥离 BOM（text 不含 U+FEFF），
			// 故比对需按"检测到编码的前导码"做偏移对齐：
			// 文件实际带 BOM（rawData 前缀 == GetPreamble()）→ 跳过前导码长度后与 text 编码比对；
			// 无 BOM（前缀不匹配）→ 从 0 比对。手工编码替代 StreamWriter，避免写端重复写前导码。
			var encoded = detected.GetBytes(text);
			var preamble = detected.GetPreamble();
			var offset = 0;
			if (preamble.Length > 0 && rawLength >= preamble.Length) {
				var prefixMatch = true;
				for (var j = 0; j < preamble.Length; j++) {
					if (rawData[j] != preamble[j]) {
						prefixMatch = false;
						break;
					}
				}
				if (prefixMatch) {
					offset = preamble.Length;
				}
			}
			for (var i = 0; i + offset < rawLength && i < encoded.Length && isText; i++) {
				isText = rawData[i + offset] == encoded[i];
			}

			if (isText) {
				content = new string(text, 0, charsRead);
			}
			return isText;
		} finally {
			// 原先异常路径（Read/Seek 失败）不释放文件流
			fileStream.Dispose();
		}
	}

	/// <summary>
	/// v1.4.7（F-004）：采样统计"不可打印控制字符"占比，超过阈值（10%）即判定为二进制。
	/// 允许文本常见空白控制符：\t(0x09) \n(0x0A) \r(0x0D) \f(0x0C)；其余 0x00–0x1F 与 DEL(0x7F) 计为控制字符。
	/// </summary>
	private static bool HasTooManyControlChars(char[] text, int length) {
		if (length <= 0) {
			return false;
		}
		var controlCount = 0;
		for (var i = 0; i < length; i++) {
			var c = text[i];
			if (c < 0x20 ? c is not ('\t' or '\n' or '\r' or '\f') : c == 0x7F) {
				controlCount++;
			}
		}
		return controlCount * 10 > length;
	}

	/// <summary>
	/// 严格解码校验：字节序列能否用指定编码无损解码（无替换字符）
	/// </summary>
	private static bool TryStrictDecode(Encoding encoding, byte[] data, int length) {
		if (length <= 0) {
			return true;
		}
		try {
			var strict = (Encoding)encoding.Clone();
			strict.DecoderFallback = DecoderFallback.ExceptionFallback;
			strict.GetCharCount(data, 0, length);
			return true;
		} catch (DecoderFallbackException) {
			return false;
		} catch {
			return false;
		}
	}

	/// <summary>
	/// 获取系统 ANSI 代码页编码（中文系统为 GBK / 936）；不可用时回退 UTF-8
	/// </summary>
	private static Encoding GetSystemAnsiEncoding() {
		try {
			var codePage = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
			if (codePage > 0) {
				return Encoding.GetEncoding(codePage);
			}
		} catch {
			// 代码页不支持（未注册 Provider 等）：回退
		}
		return Encoding.UTF8;
	}
}
