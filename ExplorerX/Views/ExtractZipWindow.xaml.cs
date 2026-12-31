using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Services;
using ExplorerX.Utils;
using MessageBox = HandyControl.Controls.MessageBox;

namespace ExplorerX.Views;

/// <summary>
/// 提取压缩文件
/// </summary>
public partial class ExtractZipWindow {
	private readonly ZipArchive zipArchive;
	private CancellationTokenSource? cts;
	private Task? extractTask;

	/// <summary>
	/// 压缩包是否已释放（0=未释放，1=已释放）。
	/// 用 Interlocked 保证幂等：任务运行中关窗时由后台任务释放，未启动任务时由 OnClosed 释放，
	/// 两条路径可能先后到达，重复 Dispose 会抛异常。
	/// </summary>
	private int archiveDisposed;

	private ExtractZipWindow(string zipPath) {
		// v1.2.9：B4A-48 —— 编码统一走 FileUtils.ZipEntryEncoding（GBK 回退；UTF-8 标志条目仍按标志解码，
		// 不受此参数影响），与 ZipItem/FolderOnlyItem 等其它 zip 打开点共用单一常量（原此处硬编码 gb2312）
		zipArchive = ZipFile.Open(zipPath, ZipArchiveMode.Read, FileUtils.ZipEntryEncoding);
		Title = Strings.Resources.Extract + ' ' + zipPath;
		InitializeComponent();
		// v0.1（Win11 字体栈）：窗口级字体（子元素继承）
		FontFamily = App.UiFontFamily;
		DestPathTextBox.Text = Path.Combine(Path.GetDirectoryName(zipPath)!, Path.GetFileNameWithoutExtension(zipPath));
		DestPathTextBox.SelectAll();
	}

	public static void Show(string zipPath) {
		try {
			new ExtractZipWindow(zipPath).Show();
		} catch (Exception e) {
			Service.Resolve<ILoggerService>().Exception(e);
		}
	}

	/// <summary>
	/// 幂等释放压缩包
	/// </summary>
	private void DisposeArchive() {
		if (Interlocked.Exchange(ref archiveDisposed, 1) == 0) {
			zipArchive.Dispose();
		}
	}

	/// <summary>
	/// 把进度更新投递到 UI 线程（非阻塞）。
	/// 必须用 BeginInvoke 而非 Invoke：后台解压任务若阻塞等待 UI 线程处理，
	/// 而此时 UI 线程又正在关闭窗口（等消息循环空闲），两者互等会造成死锁——表现为点"取消/关闭"即卡死。
	/// 窗口已关闭时静默忽略（此时 Dispatcher 已不可用）。
	/// </summary>
	private void PostToUi(Action action) {
		try {
			if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) {
				return;
			}
			Dispatcher.BeginInvoke(action);
		} catch {
			// 窗口已关闭：忽略进度更新
		}
	}

	protected override void OnClosed(EventArgs e) {
		base.OnClosed(e);
		// 解压进行中关闭：只发取消信号，不等待后台任务。
		// 后台任务会在下一个取消检查点快速返回，并在 finally 中自行释放 zipArchive
		// （原先此处 extractTask.Wait() 与任务内的 Dispatcher.Invoke 互等 → 死锁）
		if (extractTask is { IsCompleted: false }) {
			CancelExtract();
			return;  // 释放交给后台任务的 finally
		}
		DisposeArchive();
	}

	/// <summary>
	/// 取消解压任务（幂等）。
	/// 用 CancelExtract 统一封装而不是各处直接 cts?.Cancel()：
	/// 解压任务的 CTS 由该任务在结束时释放（见 ExtractButton_OnClick），
	/// 而这里可能在任务刚结束、CTS 已释放的瞬间被调用（取消/关闭按钮、窗口关闭），
	/// 对已释放的 CTS 调 Cancel 会抛 ObjectDisposedException 并沿 UI 线程逃逸导致崩溃。
	/// 此时任务已结束、取消已无意义，直接忽略。
	/// </summary>
	private void CancelExtract() {
		try {
			cts?.Cancel();
		} catch (ObjectDisposedException) {
		}
	}

	private void BrowseButton_OnClick(object sender, RoutedEventArgs e) {
		var openFolderDialog = new OpenFolderDialog(DestPathTextBox.Text);
		// v1.2.9 B4B-29：传入实际窗口句柄作为属主——原无参 ShowDialog() 以 IntPtr.Zero 调 frm.Show(NULL)，
		// 对话框不是真模态，可被主窗口压到后面
		var ownerHandle = new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(this)).Handle;
		if (openFolderDialog.ShowDialog(ownerHandle)) {
			DestPathTextBox.Text = openFolderDialog.Folder;
		}
	}

	private void CancelButton_OnClick(object sender, RoutedEventArgs e) {
		CancelExtract();
		Close();
	}

	private async void ExtractButton_OnClick(object sender, RoutedEventArgs e) {
		var destination = DestPathTextBox.Text;
		try {
			Directory.CreateDirectory(destination);
		} catch (Exception ex) {
			Service.Resolve<ILoggerService>().Exception(ex);
			return;
		}

		DestGrid.IsEnabled = ExtractButton.IsEnabled = false;
		// v1.4.7（PF-034）：总进度初值/上限固化到局部（收尾补 100% 用；任务结束后 zipArchive 已释放不再访问 Entries）
		var totalCount = zipArchive.Entries.Count;
		TotalProgressBar.Value = 0d;
		TotalProgressBar.Maximum = totalCount;
		var errorList = new List<string>();
		// v1.2.9 B4B-10：同名文件被跳过（不覆盖）的汇总。默认不再覆盖已存在文件（见下方 overwrite:false），
		// 与真实失败分开收集，给用户"跳过已存在"的明确反馈
		var skippedList = new List<string>();
		var localCts = cts = new CancellationTokenSource();
		var token = localCts.Token;
		// Do not pass the token to Task.Run: if canceled before the delegate starts,
		// its finally would never release the archive and await would fault an async void handler.
		extractTask = Task.Run(() => {
			try {
				// v1.4.7（PF-034）：总进度按时间节流（距上次投递 ≥50ms 才更新一次）——
				// 原每个条目一条 BeginInvoke(TotalProgressBar.Value += 1)（5 万条目 = 5 万次队列 + 属性写）
				var lastProgressTick = Stopwatch.GetTimestamp();
				var doneCount = 0;
				foreach (var zipArchiveEntry in zipArchive.Entries) {
					if (token.IsCancellationRequested) {
						return;
					}
					// v1.2.9 V129-02：解压前先做"已存在"预检，命中直接归入跳过列表。
					// 原实现依赖 catch 内 File.Exists 分类——CreateNew 建文件后写入中途失败
					// （磁盘满/网络断）会留下半写文件，File.Exists=true 会把真实错误误报为"文件已存在"
					if (IsExistingFileToSkip(zipArchiveEntry, destination)) {
						skippedList.Add(zipArchiveEntry.FullName);
					} else {
						try {
							// 默认不覆盖：完整写入临时文件后，以不覆盖方式移到目标路径。
							// 目标目录中的同名文件（用户数据丢失风险）
							ExtractRelativeToDirectory(zipArchiveEntry, destination, false, token);
						} catch (OperationCanceledException) when (token.IsCancellationRequested) {
							return;
						} catch (Exception ex) {
							// v1.2.9 V129-02：catch 内一律计真实错误（不再按 File.Exists 归类——
							// 半写文件会让真实错误被掩盖）
							Service.Resolve<ILoggerService>().Error(zipArchiveEntry.FullName + '\n' + ex, false);
							errorList.Add(zipArchiveEntry.FullName);
						}
					}
					doneCount++;
					var nowTick = Stopwatch.GetTimestamp();
					if (nowTick - lastProgressTick >= Stopwatch.Frequency / 20) {   // 50ms 节流窗口
						lastProgressTick = nowTick;
						var progressValue = (double)doneCount;
						PostToUi(() => TotalProgressBar.Value = progressValue);
					}
				}
			} finally {
				// 任务结束（含取消）后释放压缩包：运行中关窗时 OnClosed 不会释放，由此处负责
				DisposeArchive();
			}
		});
		// 本次解压的 CTS 随任务生命周期释放。
		// 原先只 new 从不 Dispose：令牌上的取消注册与内部资源要等 GC 才回收。
		// 不在取消/关窗路径立即释放：任务可能仍持有该 token 收尾；
		// 任务结束后统一释放，避免关闭窗口与后台任务同时使用令牌。
		// UI 侧的取消统一走 CancelExtract()，对"已释放"做了防御。
		_ = extractTask.ContinueWith(static (_, state) => ((CancellationTokenSource)state!).Dispose(), localCts,
			CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		try {
			await extractTask;
		} catch (Exception ex) {
			Service.Resolve<ILoggerService>().Exception(ex, false);
			if (!token.IsCancellationRequested) {
				MessageBox.Error(ex.Message);
			}
			return;
		}
		if (token.IsCancellationRequested) {
			return;
		}
		// v1.4.7（PF-034）：节流后最后一段进度可能未投递，收尾补齐到 100%
		TotalProgressBar.Value = totalCount;
		if (ShowWhenCompleteCheckBox.IsChecked.GetValueOrDefault()) {
			try {
				Process.Start(new ProcessStartInfo(destination) {
					UseShellExecute = true
				});
			} catch (Exception ex) {
				Service.Resolve<ILoggerService>().Exception(ex);
			}
		}
		if (errorList.Count > 0) {
			var sb = new StringBuilder();
			sb.Append(Strings.Resources._ErrorExtractFiles).Append('\n');
			var i = 0;
			for (; i < errorList.Count && i < 10; i++) {
				sb.Append(errorList[i]).Append('\n');
			}
			if (i < errorList.Count) {
				sb.Append('\n').Append(string.Format(Strings.Resources.And___More, errorList.Count - i));
			} else {
				sb.Remove(sb.Length - 1, 1);
			}
			MessageBox.Error(sb.ToString());
		}
		if (skippedList.Count > 0) {
			// v1.2.9 B4B-10：明确反馈被跳过的同名文件（默认不覆盖，避免"解压完成但文件没更新"的困惑）
			var sb = new StringBuilder();
			sb.Append(Strings.Resources.FileOrFolderAlreadyExist).Append('\n');
			var i = 0;
			for (; i < skippedList.Count && i < 10; i++) {
				sb.Append(skippedList[i]).Append('\n');
			}
			if (i < skippedList.Count) {
				sb.Append('\n').Append(string.Format(Strings.Resources.And___More, skippedList.Count - i));
			} else {
				sb.Remove(sb.Length - 1, 1);
			}
			MessageBox.Info(sb.ToString());
		}
		Close();
	}

	/// <summary>
	/// v1.2.9 V129-02：解压前"已存在"预检——计算条目落点并校验其未越出目标根目录，
	/// 命中已存在的普通文件返回 true（调用方直接归入跳过列表，不再依赖异常路径分类）。
	/// 目录条目、路径非法（含越界穿越）返回 false，交由解压逻辑自身校验与报错。
	/// 路径校验与 ZipItem.Extract 的 Zip Slip 防护一致：GetFullPath 归一化 +
	/// "根目录+分隔符"前缀校验（Ordinal 比较，防 "/foo" 前缀匹配 "/foobar" 的绕过）
	/// </summary>
	private static bool IsExistingFileToSkip(ZipArchiveEntry entry, string destinationDirectoryName) {
		try {
			var rootPath = Path.GetFullPath(destinationDirectoryName);
			var destFilePath = Path.GetFullPath(Path.Combine(rootPath, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
			// v1.2.9：TrimEnd 规范化——rootPath 本身带尾分隔符（如解压到 "D:\"）时，
			// "rootPath + 分隔符" 会变成双分隔符导致前缀校验恒失真（与 ZipItem.Extract 对齐口径）
			if (!destFilePath.StartsWith(rootPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) {
				return false;  // 越界条目：不做预检，解压时抛 IOException 计入错误列表
			}
			if (Path.GetFileName(destFilePath).Length == 0) {
				return false;  // 目录条目（末段为空）：无"已存在跳过"语义
			}
			return File.Exists(destFilePath);
		} catch {
			return false;  // 路径含非法字符等：返回 false，交由解压逻辑统一报错
		}
	}

	private void ExtractRelativeToDirectory(ZipArchiveEntry source, string destinationDirectoryName, bool overwrite, CancellationToken token) {
		token.ThrowIfCancellationRequested();
		// Note that this will give us a good DirectoryInfo even if destinationDirectoryName exists:
		var di = Directory.CreateDirectory(destinationDirectoryName);
		var destinationDirectoryFullPath = di.FullName;
		if (!destinationDirectoryFullPath.EndsWith(Path.DirectorySeparatorChar)) {
			destinationDirectoryFullPath += Path.DirectorySeparatorChar;
		}

		var fileDestinationPath = Path.GetFullPath(Path.Combine(destinationDirectoryFullPath, source.FullName));

		// v1.2.10（V129-05）：补 StringComparison.Ordinal，与同文件另两处前缀校验口径统一
		// （v1.2.9 修复 ZipItem/预检两处时遗漏此处；默认比较含文化语义，路径比较应显式 Ordinal）
		if (!fileDestinationPath.StartsWith(destinationDirectoryFullPath, StringComparison.Ordinal)) {
			throw new IOException();
		}

		if (Path.GetFileName(fileDestinationPath).Length == 0) {
			// If it is a directory:
			if (source.Length != 0) {
				throw new IOException();
			}
			Directory.CreateDirectory(fileDestinationPath);
		} else {
			// If it is a file:
			// Create containing directory:
			var directoryName = Path.GetDirectoryName(fileDestinationPath)!;
			Directory.CreateDirectory(directoryName);
			PostToUi(() => ExtractingFileTextBlock.Text = fileDestinationPath);
			ExtractToFile(source, fileDestinationPath, overwrite, token);
		}
	}

	private void ExtractToFile(ZipArchiveEntry source, string destinationFileName, bool overwrite, CancellationToken token) {
		// Write in the same directory, then move atomically. A failed or canceled
		// extraction must never leave a partial file that the next run will skip.
		var temporaryPath = destinationFileName + ".explorerx-" + Guid.NewGuid().ToString("N") + ".tmp";
		try {
			using (var fs = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0x1000, false)) {
				var length = source.Length;
				if (length > 0) {  // 空文件就不执行了
					var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(81920, length));
					var copyCount = source.Length / buffer.Length;
					var nCount = 1;
					while (copyCount > 128) {  // 如果拷贝次数太多，就减少回报次数，避免UI频繁更新
						copyCount /= 2;
						nCount *= 2;
					}
					PostToUi(() => {
						SingleProgressBar.Value = 0d;
						SingleProgressBar.Maximum = Math.Max(1, copyCount);
					});

					var n = 0;
					using var stream = source.Open();
					try {
						int bytesRead;
						while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) != 0) {
							token.ThrowIfCancellationRequested();
							fs.Write(buffer, 0, bytesRead);
							if (++n >= nCount) {
								n = 0;
								PostToUi(() => SingleProgressBar.Value += 1d);
							}
						}
					} finally {
						ArrayPool<byte>.Shared.Return(buffer);
					}
				}
			}
			token.ThrowIfCancellationRequested();
			File.SetLastWriteTime(temporaryPath, source.LastWriteTime.DateTime);
			File.Move(temporaryPath, destinationFileName, overwrite);
		} finally {
			if (File.Exists(temporaryPath)) {
				try { File.Delete(temporaryPath); } catch { /* Preserve the extraction error. */ }
			}
		}
	}
}
