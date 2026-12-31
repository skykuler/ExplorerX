using System;
using System.Collections.Generic;
using System.IO;

namespace ExplorerX.Utils;

public class Arguments {
	public bool RunInBackground { get; }

	public bool ShowHelp { get; }

	public bool RequireDebugger { get; }

	/// <summary>
	/// 允许多开：即使已有实例在运行，也独立启动一个新实例（不把命令转发给已有实例）。
	/// 用于同时运行不同版本进行对比验证。
	/// </summary>
	public bool MultiInstance { get; }

	public List<string> Paths { get; } = new();

	public Arguments(IEnumerable<string> args) {
		foreach (var arg in args) {
			if (arg.Length > 1) {
				// 以 '-' 开头的路径（如相对路径 "-mydir"）原本会被当成选项并抛 ArgumentException；
				// 无法与选项语法区分，故先做"存在的路径优先按路径处理"判定。
				// 仅在确实存在同名文件/目录时才按路径处理，选项行为不受影响
				if (arg[0] == '-' && (File.Exists(arg) || Directory.Exists(arg))) {
					Paths.Add(arg);
					continue;
				}
				if (arg[0] == '-') {
					if (arg.Length > 2 && arg[1] == '-') {
						switch (arg[2..]) {
						case "help":
							ShowHelp = true;
							break;
						case "runInBackground":
							RunInBackground = true;
							break;
						case "requireDebugger":
							RequireDebugger = true;
							break;
						case "multiInstance":
							MultiInstance = true;
							break;
						default:
							throw new ArgumentException(arg);
						}
					} else {
						switch (arg[1]) {
						case 'h':
							ShowHelp = true;
							break;
						case 'b':
							RunInBackground = true;
							break;
						// v1.2.9：删除 -o/--openInNewWindow（B4B-44）——全树无消费点（OpenInNewWindow
						// 属性除解析赋值外零引用），属"死选项"；删除后 -o 会走 default 分支明确报错，
						// 帮助文本同步只列真实支持的选项。如未来需要"新窗口打开"，应连同 MainWindow 侧消费点一起加
						case 'd':
							RequireDebugger = true;
							break;
						case 'm':
							MultiInstance = true;
							break;
						default:
							throw new ArgumentException(arg);
						}
					}
				} else {
					Paths.Add(arg);
				}
			} else {
				Paths.Add(arg);
			}
		}
	}
}