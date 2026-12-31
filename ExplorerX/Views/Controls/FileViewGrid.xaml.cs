using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Models;
using ExplorerX.Services;
using ExplorerX.Utils;
using ExplorerX.ViewModels;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 对应一个Tab，但是VisualTree中，这个Grid只有一个，切换Tab的时候ViewModel会随之切换
/// </summary>
public partial class FileViewGrid {
	public FileTabViewModel ViewModel { get; }

	/// <summary>
	/// 内置预览可读取的最大文本字节数（避免打开超大日志/数据文件时卡顿）
	/// </summary>
	private const int MaxTextPreviewBytes = 256 * 1024;

	public FileViewGrid(FileTabViewModel fileViewModel, Border parent) {
		DataContext = ViewModel = fileViewModel;
		parent.Child = this;
		InitializeComponent();
		fileViewModel.FileListView = FileListView;

		// 预览：开关切换 / 选中项变化时刷新内容
		ViewModel.PreviewRequested += RefreshPreview;
		FileListView.SelectionChanged += (_, _) => ViewModel.RequestPreviewUpdate();
		PreviewHost.FallbackRequested += ShowFallbackPreview;
		PreviewHost.PreviewCleared += ClearFallbackPreview;
		// v1.4.7（PF-021）：系统预览加载成功 → 收起"加载中"占位
		PreviewHost.PreviewShown += OnPreviewShown;
		// v1.2.9 B4B-03：标签切走再切回时 ContentPanel.Child 重挂载（FileTabControl:153），
		// HwndHost 随之销毁重建（ClearPreview），而 PreviewRequested 只在面板开关/选中变化时发，
		// 重挂载后没有任何刷新触发 → 预览窗格空白。订阅自身 Loaded（含重挂载场景）按需恢复预览
		Loaded += (_, _) => {
			if (ViewModel.IsPreviewPaneOpen) {
				RefreshPreview();
			}
		};
		// v1.2.19（M5）：Ctrl+L 聚焦地址栏（Windows 资源管理器同款快捷键）。
		// 挂 KeyDown（冒泡）而非 Preview：焦点在列表/网格各处时按键都会到达本控件
		AddHandler(KeyDownEvent, new KeyEventHandler(OnCtrlLKeyDown));
	}

	/// <summary>
	/// v1.2.19（M5）：Ctrl+L → 聚焦地址栏（AddressBar.OnGotFocus 已有全选逻辑）。
	/// 仅精确匹配"Ctrl（无 Shift/Alt）"组合；其余修饰键组合不拦截。
	/// </summary>
	private void OnCtrlLKeyDown(object sender, KeyEventArgs e) {
		if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) {
			FocusAddressBar();
			e.Handled = true;
		}
	}

	/// <summary>v1.2.19（M5）：聚焦本标签的地址栏（Ctrl+L 或外部调用）</summary>
	public void FocusAddressBar() {
		AddressBarControl.Focus();
	}

	#region 预览窗格

	/// <summary>
	/// 刷新预览内容：优先交给系统预览处理器，由其决定是否需要内置回退
	/// </summary>
	private void RefreshPreview() {
		// v1.2.10（V129-06）：开头统一隐藏"无预览"提示——原先仅"无选中"分支设置提示，
		// 有选中项等路径下提示可能残留在预览之上（PreviewHost 未触发 PreviewCleared 时）
		// 切换预览时清空内置回退元素（文本/提示）——
		// P3 内置回退激活后，"文本回退显示中 → 切到有系统处理器的文件"路径若不清理，
		// 旧文本回退会残留在新预览之上（ClearFallbackPreview 涵盖原 HideThumbnailPreview 职责）
		ClearFallbackPreview();
		if (!ViewModel.IsPreviewPaneOpen) {
			PreviewHost.Show(null);
			return;
		}
		var item = ViewModel.SelectedItems.FirstOrDefault();
		if (item == null) {
			PreviewHost.Show(null);
			PreviewFileName.Text = string.Empty;
			NoPreviewHint.Text = "PreviewSelectFile".L();
			NoPreviewHint.Visibility = Visibility.Visible;
			return;
		}
		PreviewFileName.Text = item.Name;
		// v1.4.7（PF-021）：预览加载改为 Background 延后执行，先显示"加载中"占位；
		// 系统预览成功（PreviewShown）/ 回退 / 清空（PreviewCleared）时收起。
		if (!item.IsFolder) {
			NoPreviewHint.Text = "Loading".L();
			NoPreviewHint.Visibility = Visibility.Visible;
		}
		// v1.4.7（PF-021/QA-Y3）：传入 IsFolder，避免预览宿主同步 Directory.Exists（UNC 阻塞）
		PreviewHost.Show(item.FullPath, item.IsFolder);
	}

	/// <summary>v1.4.7（PF-021）：系统预览加载成功 → 收起"加载中"占位</summary>
	private void OnPreviewShown() {
		NoPreviewHint.Visibility = Visibility.Collapsed;
	}


	/// <summary>
	/// 预览内容版本号：用于丢弃过期的异步结果。
	/// 用户快速切换选中项时，先发起的后台读取可能后完成，若不校验就会把
	/// 旧文件的内容显示在新文件的预览上
	/// </summary>
	private int fallbackPreviewGeneration;

	/// <summary>
	/// 内置回退预览：系统没有该类型的预览处理器时，用程序内置能力显示
	/// （图片、文本；均限制读取量以防大文件卡顿）。
	///
	/// 读取与解码放到后台线程：本方法由 FilePreviewHost.FallbackRequested 在 UI 线程触发，
	/// 原实现同步做 File.OpenRead 与 BitmapImage.EndInit —— 选中网络路径/慢盘/大图时
	/// 会直接卡住 UI（卡顿时长等于磁盘/解码耗时）。
	///
	/// 本方法是 async void：异常无法被调用方捕获，故整体包 try/catch（异常逃逸会终止进程）
	/// </summary>
	private async void ShowFallbackPreview(string fullPath) {
		var generation = ++fallbackPreviewGeneration;
		ClearFallbackPreview();
		if (!File.Exists(fullPath)) {
			ShowNoPreviewHint();
			return;
		}
		var ext = Path.GetExtension(fullPath).ToLowerInvariant();
		try {
			switch (ext) {
			// v1.2.9 B4B-05：SVG 必须留在 UI 线程创建——IconHelper.Svg2ImageSource 返回未 Freeze 的
			// DrawingImage（Freezable 只能被创建它的线程访问），原实现放进 Task.Run 后 UI 线程赋值必抛异常、
			// 被 catch 吞掉后只显示"无法预览"。IconHelper 属其他工程师文件，此处只在调用侧改为同步执行
			case ".svg":
				var svgImage = LoadImageForPreview(fullPath, ext);
				if (svgImage != null) {
					FallbackImagePreview.Source = svgImage;
					FallbackImagePreview.Visibility = Visibility.Visible;
					return;
				}
				break;
			// 图片：后台解码后回填
			case ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff" or ".ico":
				var image = await Task.Run(() => {
					try {
						return LoadImageForPreview(fullPath, ext);
					} catch (Exception e) {
						App.Log("[Preview] 图片解码失败: " + e.Message);
						return null;
					}
				});
				if (generation != fallbackPreviewGeneration) {
					return;  // 已切换到别的文件，丢弃本次结果
				}
				if (image != null) {
					FallbackImagePreview.Source = image;
					FallbackImagePreview.Visibility = Visibility.Visible;
					return;
				}
				break;
			// 文本/代码：后台读取前一段内容后回填
			case ".txt" or ".log" or ".ini" or ".inf" or ".csv" or ".json" or ".xml" or ".yml" or ".yaml" or
				".md" or ".cs" or ".cpp" or ".c" or ".h" or ".hpp" or ".js" or ".ts" or ".py" or ".java" or
				".html" or ".htm" or ".css" or ".xaml" or ".config" or ".bat" or ".cmd" or ".ps1" or ".sh" or ".reg":
				var text = await Task.Run(() => ReadTextPreview(fullPath));
				if (generation != fallbackPreviewGeneration) {
					return;  // 同上
				}
				if (text != null) {
					FallbackTextPreview.Text = text;
					FallbackTextPreview.Visibility = Visibility.Visible;
					return;
				}
				break;
			}
		} catch (Exception e) {
			App.Log("[Preview] 内置预览失败: " + e.Message);
		}
		if (generation == fallbackPreviewGeneration) {
			ShowNoPreviewHint();
		}
	}

	/// <summary>
	/// 读取文本预览内容（后台线程调用）。
	/// 返回 null 表示不是可识别的文本（调用方显示"无法预览"提示）
	/// </summary>
	private static string? ReadTextPreview(string fullPath) {
		if (!FileUtils.IsTextFile(out var encoding, fullPath)) {
			return null;
		}
		using var fs = File.OpenRead(fullPath);
		var length = (int)Math.Min(fs.Length, MaxTextPreviewBytes);
		var buffer = new byte[length];
		var read = fs.Read(buffer, 0, length);
		// v1.2.9 B4B-40：按字节截断可能把多字节字符（中文 UTF-8 等）切成两半，
		// 直接 GetString 会在尾部产生乱码字符；Decoder 在 flush:false 下只输出完整字符，
		// 不完整的尾部序列被安全丢弃
		var decoder = encoding.GetDecoder();
		var chars = new char[encoding.GetMaxCharCount(read)];
		var charCount = decoder.GetChars(buffer, 0, read, chars, 0, false);
		return new string(chars, 0, charCount);
	}

	/// <summary>
	/// 加载预览图片（含 SVG 与超大图限制）
	/// </summary>
	private static ImageSource? LoadImageForPreview(string fullPath, string ext) {
		if (ext == ".svg") {
			return IconHelper.Svg2ImageSource(fullPath);
		}
		var bitmap = new BitmapImage();
		bitmap.BeginInit();
		bitmap.CacheOption = BitmapCacheOption.OnLoad;   // 立即读入内存，释放文件句柄（避免占用被预览的文件）
		bitmap.UriSource = new Uri(fullPath, UriKind.Absolute);
		bitmap.DecodePixelWidth = 1920;                  // 超大图限制解码尺寸，防内存峰值
		bitmap.EndInit();
		bitmap.Freeze();
		return bitmap;
	}

	private void ShowNoPreviewHint() {
		NoPreviewHint.Text = "NoPreviewAvailable".L();
		NoPreviewHint.Visibility = Visibility.Visible;
	}

	private void ClearFallbackPreview() {
		FallbackImagePreview.Source = null;
		FallbackImagePreview.Visibility = Visibility.Collapsed;
		FallbackTextPreview.Text = null;
		FallbackTextPreview.Visibility = Visibility.Collapsed;
		NoPreviewHint.Visibility = Visibility.Collapsed;
	}

	/// <summary>
	/// 拖动分隔条调整预览窗格宽度（向左拖 → 预览变宽）。
	/// 必须整体保护：DragDelta 在鼠标移动时高频触发，本方法是普通方法（非 async void），
	/// 但 SetWidth 内部触发 ViewModel 属性通知 → 预览 Border 宽度绑定更新 → 布局重排，
	/// 期间任何布局异常（如预览处理器窗口尺寸回写冲突）都会从这里逃逸。
	/// </summary>
	private void PreviewSplitter_OnDragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e) {
		try {
			// HorizontalChange 为向右的位移量，而预览面板在右侧：向右拖应当变窄，故取负
			ViewModel.PreviewPaneWidth -= e.HorizontalChange;
		} catch (Exception ex) {
			App.Log("[Preview] 拖动分隔条调整宽度失败: " + ex.Message);
		}
	}

	#endregion

	/// <summary>
	/// 地址栏回车导航。
	/// 必须自带异常保护：本方法是 async void，异常无法被调用方捕获 → 直接抛到
	/// DispatcherUnhandledException → App 设 Handled=false → 进程终止。
	/// 而这里恰是最容易出异常的地方——用户输入不可访问的路径（U 盘拔出、网络盘断开、
	/// 权限不足、路径已删除）都会让 LoadDirectoryAsync 抛出，且该方法只有 try/finally 无 catch。
	/// 对照：同文件的 AddressBar_OnPopupItemClicked 早已如此保护，此处补齐。
	/// </summary>
	private async void AddressBar_OnPreviewKeyDown(object sender, KeyEventArgs e) {
		var addressBar = (AddressBar)sender;
		switch (e.Key) {
		case Key.Enter:
			// 必须在 await 之前置位：LoadDirectoryAsync 会在首个 await 处让出控制权，
			// 本方法同步返回后事件继续冒泡到 MainWindow.OnKeyDown，那里对 Enter 执行
			// "打开当前选中项"。原先 Handled 写在 await 之后（此时事件早已处理完毕），
			// 导致"地址栏回车导航"会顺手把列表里选中的文件也打开一次
			e.Handled = true;
			try {
				await ViewModel.LoadDirectoryAsync(addressBar.Text);
			} catch (Exception ex) {
				App.Log("[FileViewGrid] 地址栏导航失败: " + ex.Message);
				ContentDialog.Error(ex.Message, "CannotOpenPath".L(), ViewModel.OwnerWindow);
			}
			ViewModel.OwnerWindow.ClearTextBoxFocus();
			break;
		case Key.Escape:
			ViewModel.OwnerWindow.ClearTextBoxFocus();
			e.Handled = true;
			break;
		}
	}

	private async void AddressBar_OnPopupItemClicked(FolderOnlyItem onlyItem) {
		try {
			await ViewModel.LoadDirectoryAsync(onlyItem.FullPath);
		} catch (Exception ex) {
			Service.Resolve<ILoggerService>().Exception(ex);
		}
	}
}
