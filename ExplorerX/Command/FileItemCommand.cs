using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Models;
using ExplorerX.Services;
using ExplorerX.Shell32;
using ExplorerX.Utils;
using ExplorerX.Views;
using ExplorerX.Views.Controls;
using HandyControl.Data;
using Hc = HandyControl.Controls;

namespace ExplorerX.Command;

// v1.3.2（P1-2 修复）：本文件原先用 FileTabControl.MouseOverTabControl（**鼠标悬停窗格**）定位
// "操作完成后要刷新的目标"。分屏/多窗口下快速切换后，悬停窗格可能已切到别的目录，
// 于是把 destPaths/zipPath 投递到不属于它的列表里 —— 产生"路径不属于该目录"的幽灵条目，
// 重命名/跳转也会作用到错误窗格。现统一改用 TabControlProvider()（**本命令所属窗格**）。
public class FileItemCommand : ICommand {
	public Func<IEnumerable<FileListViewItem>?> SelectedItemsProvider { get; init; } = null!;

	public Func<FileTabControl?> TabControlProvider { get; init; } = null!;

	/// <summary>
	/// 当前操作的目录
	/// </summary>
	public virtual FolderItem Folder { get; set; } = null!;

	/// <summary>
	/// 命令可用性（WPF 据此自动置灰菜单项/按钮）。
	/// 原先恒为 true："剪切/复制/删除/重命名"在没有选中项时依然可点，点了才发现什么都没发生。
	/// 注意：Items 来自 SelectedItemsProvider，可能为 null 或空集合；CanExecute 里逃逸的异常
	/// 会直接在 UI 交互中冒泡成崩溃，故整体兜底
	/// </summary>
	public bool CanExecute(object? parameter) {
		try {
			return parameter switch {
				// 需要选中项的命令：Cut/Copy/Delete/Rename 以及其它针对选中项的打开/编辑操作
				"Open" or "RunAs" or "OpenInNewTab" or "OpenInNewWindow" or "OpenDirectory"
					or "CopyAsPath" or "Cut" or "Copy" or "Rename" or "Delete" or "Edit" or "Unzip" => Items.Count > 0,
				FileAssocItem => Items.Count > 0,
				// Paste/Terminal/Properties/ShowMore 等针对当前目录（Folder）的命令无需选中项
				_ => true
			};
		} catch (Exception e) {
			// 选择项提供者/集合访问异常不应让菜单无法弹出
			App.Log("[FileItemCommand] CanExecute 失败: " + e);
			return false;
		}
	}

	private readonly List<FileListViewItem> emptyItems = new();

	protected IReadOnlyList<FileListViewItem> Items => SelectedItemsProvider.Invoke()?.ToList() ?? emptyItems;

	protected IReadOnlyList<FileListViewItem> Folders => SelectedItemsProvider.Invoke()?.Where(static i => i.IsFolder).ToList() ?? emptyItems;

	public async void Execute(object? param) {
		// async void 是 ICommand 的签名要求，异常无法被调用方 await 观察：任何逃逸的异常
		// 都会成为未处理异常导致闪退，故整个方法体兜底（记录日志并提示，不向外抛）
		try {
			await ExecuteCore(param);
		} catch (Exception e) {
			Service.Resolve<ILoggerService>().Exception(e, false);
			ContentDialog.Error(e.Message);
		}
	}

	private async Task ExecuteCore(object? param) {
		switch (param) {
		case string str:
			switch (str) {
			case "Open":
			case "RunAs":  // 打开文件，RunAs 以管理员运行
				foreach (var item in Items) {
					// v1.4.7（F-005）：目录项导航必须用"发起命令的窗格"（TabControlProvider），
					// 不能再用 MouseOverTabControl（悬停窗格）——分屏下焦点在 B、鼠标停在 A 时回车会导航 A
					OpenFile(item, str == "RunAs", TabControlProvider?.Invoke());
				}
				break;
			case "OpenInNewTab": {
				var tabControl = TabControlProvider.Invoke();
				if (tabControl == null) {
					return;
				}
				foreach (var item in Folders) {
					await tabControl.OpenPathInNewTabAsync(item.FullPath);
				}
				break;
			}
			case "OpenInNewWindow":
				foreach (var item in Folders) {
					new MainWindow(item.FullPath).Show();
				}
				break;
			case "OpenDirectory": {
				var tabControl = TabControlProvider.Invoke();
				if (tabControl == null) {
					return;
				}
				var items = Items;
				if (items.Count == 0) {
					return;
				}
				// SelectedTab 在无标签时返回 null（并发关闭的瞬态），需判空
				if (tabControl.SelectedTab is not { } selectedTab) {
					return;
				}
				await selectedTab.LoadDirectoryAsync(FileUtils.GetFileLocation(items[0].FullPath), true, items[0].FullPath);  // 第一个在选中的标签页打开
				for (var i = 1; i < items.Count; i++) {
					await tabControl.OpenPathInNewTabAsync(FileUtils.GetFileLocation(items[i].FullPath), items[i].FullPath);  // 如果还有，就新建标签页打开
				}
				break;
			}
			case "CopyAsPath": {
				var items = Items;
				if (items.Count == 0) {
					return;
				}
				var text = string.Join(' ', items.Select(i => $"\"{i.FullPath}\""));
				// 剪贴板可能被其它进程短暂占用（CLIPBRD_E_CANT_OPEN）：重试后仍失败会提示，不会抛异常
				SetClipboardWithRetry(() => Clipboard.SetText(text));
				break;
			}
			case "Copy":
			case "Cut": {
				var items = Items;
				if (items.Count > 0) {
					// v1.4.7（F-017）：拆语义——虚拟目录（主页/zip 等）不可剪切；真实只读目录（只读卷/只读属性）同样降级为复制
					var isCut = !Folder.IsVirtual && !Folder.IsReadonly && str == "Cut";
					var visualPaths = items.Where(static item => item is FileSystemItem or DiskDriveItem).Select(static item => item.FullPath).ToArray();
					var data = new DataObject(DataFormats.FileDrop, visualPaths);
					data.SetData("IsCut", isCut);
					// 同时写入系统标准格式 Preferred DropEffect（B1-18）：4 字节小端 DWORD
					// （DROPEFFECT_MOVE=2 / DROPEFFECT_COPY=1）。系统资源管理器只认该格式——
					// 仅写私有 IsCut 时，ExplorerX 剪切 → 系统粘贴会被按"复制"处理（源文件不删）
					data.SetData(PreferredDropEffectFormat, new MemoryStream(BitConverter.GetBytes(isCut ? DropEffectMove : DropEffectCopy)));
					SetClipboardWithRetry(() => Clipboard.SetDataObject(data));
					// v1.2.19（M3）：剪切/复制视觉状态——剪切 → 记录并使条目变暗；复制 → 清除既有剪切显示
					if (isCut) {
						CutStateTracker.Set(visualPaths);
					} else {
						CutStateTracker.Clear();
					}
					ApplyCutVisualToCurrentList();
				}
				break;
			}
			case "Paste": {
				if (Folder.IsReadonly) {
					break;
				}
				// v1.2.29（用户反馈修复）：同 DataObjectContent.Parse ——
				// 不能对剪贴板对象做具体实现类判断（Clipboard.GetDataObject() 返回 OLE/COM 包装），
				// 否则整段粘贴逻辑被静默跳过，用户看到的就是"粘贴没反应"
				var clipData = Clipboard.GetDataObject();
				if (clipData != null && clipData.GetDataPresent(DataFormats.FileDrop)
				    && clipData.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } filePaths) {
						// 剪切判定（B1-18）：优先读系统标准格式 Preferred DropEffect，
						// 私有 IsCut 仅作回退（旧版本 ExplorerX 写入的剪贴板没有标准格式）。
						// 标准格式为 MOVE 时按移动处理；COPY/缺失/损坏均按复制
						bool isCut;
						if (TryReadPreferredDropEffect(clipData, out var isMove)) {
							isCut = isMove;
						} else {
							isCut = clipData.GetData("IsCut") is bool i && i;
						}
						var destPaths = filePaths.Select(path => Path.Combine(Folder.FullPath, Path.GetFileName(path))).ToList();
					try {
						if (!await Task.Run(() => FileUtils.FileOperation(isCut ? FileOpType.Move : FileOpType.Copy, filePaths, destPaths))) {
							break;  // User canceled: keep clipboard and cut feedback intact.
						}
						TabControlProvider()?.SelectedTab?.FileListView?.SelectItems(destPaths);
						// v1.2.19（M3）：粘贴完成 → 清除"已剪切待粘贴"视觉状态（源目录切回时不再变暗）
						CutStateTracker.Clear();
						ApplyCutVisualToCurrentList();
					} catch (Exception e) {
						Service.Resolve<ILoggerService>().Exception(e, false);
						ContentDialog.Error(e.Message);
					}
				}
				break;
			}
			case "Rename": {
				if (Folder.IsReadonly) {
					break;
				}
				var items = Items;
				switch (items.Count) {
				case 0:
					return;
				case 1:
					TabControlProvider()?.SelectedTab?.StartRename(items[0]);
					break;
				default:
					BatchRenameControl.Show(items, MainWindow.FocusedWindow!);
					break;
				}
				break;
			}
			case "Delete": { // 删除一个或多个文件，按住shift就是强制删除
				var items = Items;
				if (items.Count == 0) {
					break;
				}
				if (Folder.IsReadonly) {
					break;
				}
				if ((Keyboard.Modifiers & ModifierKeys.Shift) != ModifierKeys.Shift) { // 没有按Shift
					if (!Settings.Current[Settings.CommonSettings.DontAskWhenRecycle].AsBoolean()) {
						if (ContentDialog.Ask("#AreYouSureToRecycleTheseFiles".L()) == ContentDialog.ContentDialogResult.Cancel) {
							break;
						}
					}
					try {
						await Task.Run(() => FileUtils.FileOperation(FileOpType.Delete, items.Where(static item => item is FileSystemItem).Select(static item => item.FullPath).ToArray()));
					} catch (Exception e) {
						Service.Resolve<ILoggerService>().Exception(e, false);
						ContentDialog.Error(e.Message);
					}
				} else {
					if (!Settings.Current[Settings.CommonSettings.DontAskWhenDelete].AsBoolean()) {
						if (ContentDialog.Ask("#AreYouSureToDeleteTheseFilesPermanently".L()) == ContentDialog.ContentDialogResult.Cancel) {
							break;
						}
					}
					
					var failedFiles = new List<string>();
					// v1.3.2（P1-4 修复）：永久删除是**同步阻塞 I/O**，原实现直接在 UI 线程逐项
					// Directory.Delete / File.Delete —— 大目录（或慢速/网络盘）时界面完全冻结且无任何进度，
					// 用户只能强杀进程；而"删除到回收站"分支本就在 Task.Run 里，两者不一致。
					// 现统一移到后台线程。items 是 UI 线程取的快照、failedFiles 仅在后台写入并在 await 后读取，
					// 单线程顺序执行，无并发问题。
					await Task.Run(() => {
						foreach (var item in items) {
							if (item is FileSystemItem fsi) {
								try {
									if (fsi.IsFolder) {
										Directory.Delete(fsi.FullPath, true);
									} else {
										File.Delete(fsi.FullPath);
									}
								} catch (Exception e) {
									Service.Resolve<ILoggerService>().Exception(e, false);
									failedFiles.Add(fsi.FullPath);
								}
							}
						}
					});
					if (failedFiles.Count > 0) {
						ContentDialog.Error(string.Join('\n', failedFiles), "TheFollowingFilesFailedToDelete".L());
					}
				}
				break;
			}
			case "Properties": {
				var items = Items;
				if (items.Count == 0) {
					Shell32Interop.ShowProperties(Folder);
				} else {
					foreach (var item in items) {
						Shell32Interop.ShowProperties(item);
					}
				}
				break;
			}
			case "Edit":
				foreach (var item in Items.Where(static i => i is FileItem { IsEditable: true })) {
					OpenFileWith(item, Settings.Current["Common.DefaultTextEditor"].AsString());
				}
				break;
		case "Unzip":
			if (Folder.IsReadonly) {
				break;
			}
			foreach (var item in Items.Where(static i => i is FileItem { IsZip: true })) {
				ExtractZipWindow.Show(item.FullPath);
			}
			break;
		case "CompressZip": {   // v1.2.19（M6）：压缩为 ZIP 文件（选中文件/文件夹 → 当前目录）
			if (Folder.IsReadonly) {
				break;
			}
			var sources = Items.Where(static item => item is FileSystemItem)
				.Select(static item => item.FullPath)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToArray();
			if (sources.Length == 0) {
				break;
			}
			try {
				var zipPath = FileUtils.BuildUniqueZipPath(Folder.FullPath, sources);
				await Task.Run(() => FileUtils.CompressToZip(sources, zipPath));
				// 与粘贴后的行为对齐：选中新产物（列表由文件监视器自动刷新）
				TabControlProvider()?.SelectedTab?.FileListView?.SelectItems(new[] { zipPath });
			} catch (Exception e) {
				Service.Resolve<ILoggerService>().Exception(e, false);
				ContentDialog.Error(e.Message);
			}
			break;
		}
			case "Terminal":
				// v1.4.7（PF-027）：路径查找（首次可能启动 where.exe，50–300ms）改到后台线程，完成后启动终端
				await Terminal.RunTerminalAsync(Folder.FullPath);
				break;
			case "ShowMore": {
				var configure = Service.Resolve<IConfigureService>();
				if (!configure.LoadBoolean("ShowMore")) {
					Hc.MessageBox.Info("#ShowMore".L());
					configure.Save("ShowMore", true);
				}
				var items = Items;
				if (items.Count == 0) {
					// 无选中项（在空白处"显示更多选项"）：应弹出文件夹"背景"菜单，
					// 而非把文件夹当项目弹项目菜单（与系统资源管理器行为一致）
					if (Folder is ISpecialFolder specialFolder) {
						Shell32Interop.ShowShellBackgroundContextMenu(specialFolder.Csidl);
					} else {
						// v1.4.3（用户反馈修复）：同样挂接"新建 → 文件夹"拦截——
						// 改走程序内建创建逻辑（CreateCommand → 新建后自动进入内联重命名）。
						// 本命令作用于当前目录，当前可见标签即所属标签（TabControlProvider 同源）
						Shell32Interop.ShowShellBackgroundContextMenu(Folder.FullPath,
							() => TabControlProvider()?.SelectedTab?.CreateCommand.Execute(CreateFolderItem.Singleton));
					}
				} else {
					if (items[0] is ISpecialFolder) {
						Debug.Assert(items.All(static i => i is ISpecialFolder));
						Shell32Interop.ShowShellContextMenu(items.Select(static i => ((ISpecialFolder)i).Csidl).ToArray());
					} else {
						Shell32Interop.ShowShellContextMenu(items.Select(static i => i.FullPath).ToArray());
					}
				}
				break;
			}
			}
			break;
		case FileAssocItem fileAssoc:
			if (Items.Count > 0) {  // 防御：无选中项时 Items[0] 越界
				fileAssoc.Run(Items[0].FullPath);
			}
			break;
		}
	}

	/// <summary>系统标准剪贴板格式名（CFSTR_PREFERREDDROPEFFECT）：4 字节 DWORD 描述优先拖放效果</summary>
	private const string PreferredDropEffectFormat = "Preferred DropEffect";

	/// <summary>DROPEFFECT_MOVE=2：剪切语义（粘贴方执行移动并删除源）</summary>
	private const int DropEffectMove = 2;

	/// <summary>DROPEFFECT_COPY=1：复制语义</summary>
	private const int DropEffectCopy = 1;

	/// <summary>
	/// 读取系统标准格式 Preferred DropEffect（B1-18），判断剪贴板内容应为"移动"还是"复制"。
	/// 原生数据为 4 字节小端 DWORD 流（TYMED_ISTREAM）；WPF 读出通常为 MemoryStream，
	/// 个别来源可能为 byte[]，两种都接受。仅当读到 == DROPEFFECT_MOVE 时返回 true（isMove）；
	/// 格式缺失、内容损坏或为 COPY/NONE 等取值时返回 false（调用方回退私有 IsCut）
	/// </summary>
	private static bool TryReadPreferredDropEffect(IDataObject data, out bool isMove) {
		isMove = false;
		try {
			if (!data.GetDataPresent(PreferredDropEffectFormat, true)) {
				return false;
			}
			byte[]? bytes = data.GetData(PreferredDropEffectFormat, true) switch {
				MemoryStream stream => stream.ToArray(),
				byte[] array => array,
				_ => null
			};
			if (bytes == null || bytes.Length < 4) {
				return false;
			}
			isMove = BitConverter.ToInt32(bytes, 0) == DropEffectMove;
			return true;
		} catch {
			// 外部剪贴板数据异常（格式损坏/被占用）：视为未提供该格式，回退私有 IsCut
			return false;
		}
	}

	/// <summary>
	/// 剪贴板写入（带重试）。
	/// 剪贴板是全局共享资源，常被其它进程短暂占用而抛 COMException（CLIPBRD_E_CANT_OPEN 0x800401D0），
	/// 属于典型瞬时故障：原实现直接调用，一次失败就会沿 async void 冒泡导致闪退。
	/// 这里失败后间隔 50ms 重试 3 次；仍失败则记录日志并提示（不再抛出）
	/// </summary>
	/// <param name="setClipboard">具体的剪贴板写入操作</param>
	private static void SetClipboardWithRetry(Action setClipboard) {
		Exception? lastError = null;
		for (var attempt = 0; attempt < 4; attempt++) {   // 首次尝试 + 最多 3 次重试
			try {
				setClipboard();
				return;
			} catch (Exception e) {
				lastError = e;
				if (attempt < 3) {
					Thread.Sleep(50);
				}
			}
		}
		// 走到这里说明 4 次尝试全部失败（lastError 必不为 null）
		Service.Resolve<ILoggerService>().Exception(lastError!, false);
		ContentDialog.Error(lastError!.Message);
	}

	/// <summary>
	/// v1.2.19（M3）：把剪切视觉状态套用到当前鼠标所在列表（Cut / Copy / Paste 后调用）。
	/// 其它标签/窗口的列表在各自下次"目录加载完成"时通过 CutStateTracker.Apply 自愈
	/// （见 FileListView.OnViewModelPropertyChanged 的 IsLoading 分支）。
	/// </summary>
	// 注：本方法为静态工具（无实例上下文），"当前列表"取鼠标所在窗格是**有意**的；
	// 它只影响剪切视觉状态，不写入任何路径，与 P1-2 的"幽灵条目"问题无关。
	private static void ApplyCutVisualToCurrentList() {
		var items = FileTabControl.MouseOverTabControl?.SelectedTab?.FileListView?.ViewModel.Items;
		if (items != null) {
			CutStateTracker.Apply(items);
		}
	}

	/// <summary>
	/// 运行或打开一个文件
	/// </summary>
	/// <param name="item"></param>
	/// <param name="runAs">是否以管理员方式执行，仅对可执行文件有效</param>
	/// <param name="targetTabControl">v1.4.7（F-005）：目录项导航的目标窗格——由调用方传入"发起命令的窗格"
	/// （命令 → TabControlProvider()；双击 → 所属标签的 OwnerTabControl）。为 null 时回退统一解析入口</param>
	public static void OpenFile(FileListViewItem item, bool runAs, FileTabControl? targetTabControl = null) {
		switch (item) {
		case FolderItem folder:
			// v1.4.7（F-005）：原实现用 FileTabControl.MouseOverTabControl（悬停窗格）：分屏下焦点在 B、
			// 鼠标停在 A 时回车打开文件夹 → A 导航到该文件夹、B 不动
			_ = (targetTabControl ?? FileTabControl.ResolveCurrentTabControl())?.SelectedTab?.LoadDirectoryAsync(folder.FullPath);
			break;
		case ZipFileItem zipFile:
			var zipArchive = zipFile.ZipArchive;
			if (zipFile.IsExecutable && zipArchive.Entries.Count > 1) {
				var result = Hc.MessageBox.Show(new MessageBoxInfo {
					Caption = "Question".L(),
					Image = MessageBoxImage.Question,
					Message = "#ZipFileIsExecutable".L(),
					Button = MessageBoxButton.YesNoCancel,
					YesButtonText = "ExtractAll".L(),
					NoButtonText = "RunAnyway".L(),
					CancelButtonText = "Cancel".L()
				});
				switch (result) {
				case MessageBoxResult.Yes:
					ExtractZipWindow.Show(zipFile.ZipPath);
					return;
				case MessageBoxResult.No:
					break;
				default:
					return;
				}
			}
			Task.Run(() => {
				try {
					var tempPath = FolderUtils.GetRandomFolderInTemp(Path.GetFileName(zipFile.ZipPath));
					OpenFile(zipFile.Extract(tempPath, false), runAs);
					// 延迟清理临时解压目录：进程可能仍占用文件，30 秒后删除，失败静默
					_ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => {
						try {
							Directory.Delete(tempPath, true);
						} catch (Exception) {
							// 文件仍被占用则忽略，下次启动清理由系统临时目录机制兜底
						}
					});
				} catch (Exception e) {
					// 解压失败（磁盘满/权限/zip 损坏）：记录日志，避免后台线程未观察异常
					Service.Resolve<ILoggerService>().Exception(e, false);
				}
			});
			break;
		default:
			OpenFile(item.FullPath, runAs);
			break;
		}
	}

	private static void OpenFile(string filePath, bool runAs) {
		try {
			var psi = new ProcessStartInfo {
				FileName = filePath,
				UseShellExecute = true,
				WorkingDirectory = Path.GetDirectoryName(filePath) ?? string.Empty
			};
			if (runAs && FileUtils.IsExecutable(filePath)) {
				psi.Verb = "runas";
			}
			Process.Start(psi);
		} catch (Exception e) {
			if (e is Win32Exception win32) {
				switch (win32.NativeErrorCode) {
				case 1155:  // 找不到程序打开
					Shell32Interop.ShowOpenAsDialog(filePath);
					return;
				case 1223:  // 操作被用户取消
					return;
				}
			}
			Hc.MessageBox.Error(e.Message, "FailedToOpenFile".L());
		}
	}

	/// <summary>
	/// 用某应用打开文件
	/// </summary>
	/// <param name="item"></param>
	/// <param name="app"></param>
	private static void OpenFileWith(FileListViewItem item, string app) {
		try {
			Process.Start(new ProcessStartInfo {
				FileName = app,
				// 用统一的转义规则：直接拼 '"' + path + '"' 时，
				// 以反斜杠结尾的路径（如驱动器根目录 C:\）会让结尾引号被反斜杠转义，
				// 传过去的参数会多带一个引号甚至吞掉后续参数
				Arguments = FileUtils.QuoteCommandLineArgument(item.FullPath),
				UseShellExecute = true
			});
		} catch (Exception e) {
			Hc.MessageBox.Error(e.Message, "FailedToOpenFile".L());
		}
	}
	
	public event EventHandler? CanExecuteChanged;
}

public class FolderOnlyItemCommand : FileItemCommand {
	/// <summary>
	/// 侧边栏"此电脑"菜单操作的是所选项的父级（即"此电脑"本身）。
	/// SelectedItemsProvider 在未选中任何项时返回空集合，原实现直接 Items[0] 会越界；
	/// 这里判空后返回 null! 兜底——调用点（Cut/Delete 等）都先经 CanExecute 校验选中项，
	/// 选中项为空时不会读取 Folder
	/// </summary>
	public override FolderItem Folder => Items.Count > 0 && Items[0] is FolderOnlyItem item ? item.Parent : null!;
}
