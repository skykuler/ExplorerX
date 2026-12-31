using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Media;

namespace ExplorerX.Utils; 

/// <summary>
/// 与Windows终端有关的类
/// </summary>
internal static class Terminal {
	// 惰性：FindFileLocation 首次访问会启动 where 进程，静态初始化在 UI 线程首次访问时阻塞
	private static readonly Lazy<string?> TerminalPathLazy = new(static () => FileUtils.FindFileLocation("WindowsTerminal.exe"));

	public static string? WindowsTerminalPath => TerminalPathLazy.Value;

	public const string CmdPath = @"C:\Windows\System32\cmd.exe";

	private static readonly Lazy<ImageSource> TerminalIconLazy = new(static () => IconHelper.GetLargeIcon(WindowsTerminalPath ?? CmdPath, false));

	public static ImageSource TerminalIcon => TerminalIconLazy.Value;

	public static void RunTerminal(string workingPath) {
		Process.Start(new ProcessStartInfo {
			WorkingDirectory = workingPath,
			FileName = WindowsTerminalPath ?? CmdPath,
			UseShellExecute = true
		});
	}

	/// <summary>
	/// v1.4.7（PF-027）：异步版"在此处打开终端"——路径解析（首次会同步启动 where.exe，约 50–300ms）
	/// 放到线程池执行后再 Process.Start，避免首次点击时冻结 UI 线程。
	/// </summary>
	public static async Task RunTerminalAsync(string workingPath) {
		var fileName = await Task.Run(static () => WindowsTerminalPath ?? CmdPath);
		Process.Start(new ProcessStartInfo {
			WorkingDirectory = workingPath,
			FileName = fileName,
			UseShellExecute = true
		});
	}
}