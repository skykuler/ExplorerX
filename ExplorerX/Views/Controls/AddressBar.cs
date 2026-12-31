using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExplorerX.Command;
using ExplorerX.Models;
using ExplorerX.Utils;

namespace ExplorerX.Views.Controls;

internal class AddressBar : TextBox {
	public static readonly DependencyProperty FullPathProperty = DependencyProperty.Register(
		nameof(FullPath), typeof(string), typeof(AddressBar), new PropertyMetadata(null, FullPath_OnChanged));

	/// <summary>
	/// 地址路径
	/// </summary>
	public string FullPath {
		get => (string)GetValue(FullPathProperty);
		set => SetValue(FullPathProperty, value);
	}

	/// <summary>
	/// 路径上的每个文件夹
	/// </summary>
	public ObservableCollection<FolderOnlyItem> Items { get; } = new();

	public SimpleCommand ItemClickedCommand { get; }

	public event Action<FolderOnlyItem>? PopupItemClicked;

	private ScrollViewer? scrollViewer;
	private ScrollViewer? contentHost;

	public AddressBar() {
		ItemClickedCommand = new SimpleCommand(Item_OnClicked);
		Items.Add(FolderOnlyItem.Home);  // index0一定是Home
		Text = "ThisPC".L();
	}

	/// <summary>
	/// 创建路径第一段（盘符或 UNC 根）：UNC（\\server）不是盘符，new DriveInfo 会抛异常
	/// </summary>
	private static FolderOnlyItem CreateRootItem(string fullPath, FolderOnlyItem parent) {
		return fullPath.Length >= 2 && fullPath[1] == ':'
			? new FolderOnlyItem(new DriveInfo(fullPath[..1]))
			: new FolderOnlyItem(new DirectoryInfo(fullPath), parent);
	}

	private void Item_OnClicked(object? args) {
		switch (args) {
		case FolderOnlyItem item:
			PopupItemClicked?.Invoke(item);
			break;
		case RoutedEventArgs { OriginalSource: MenuItem { DataContext: FolderOnlyItem item } }:
			item.Parent.IsExpanded = false;
			PopupItemClicked?.Invoke(item);
			break;
		}
	}

	public override void OnApplyTemplate() {
		base.OnApplyTemplate();
		// 用 as 取模板子元素并判空：模板可能被替换或尚未应用完整，
		// 原先的强转（!）在异常时序下会抛 NullReferenceException
		scrollViewer = GetTemplateChild("ScrollViewer") as ScrollViewer;
		scrollViewer?.ScrollToRightEnd();
		contentHost = GetTemplateChild("PART_ContentHost") as ScrollViewer;
	}

	protected override void OnGotFocus(RoutedEventArgs e) {
		base.OnGotFocus(e);
		if (scrollViewer != null) {
			scrollViewer.Visibility = Visibility.Collapsed;
		}
		if (contentHost != null) {
			contentHost.Visibility = Visibility.Visible;
		}
		Dispatcher.BeginInvoke(SelectAll);
	}

	protected override void OnLostFocus(RoutedEventArgs e) {
		base.OnLostFocus(e);
		if (contentHost != null) {
			contentHost.Visibility = Visibility.Collapsed;
		}
		if (scrollViewer != null) {
			scrollViewer.Visibility = Visibility.Visible;
		}
		Text = FullPath;
	}

	/// <summary>
	/// v1.2.9 B4B-06/B4B-34：zip 段判定统一 OrdinalIgnoreCase（Windows 文件名不区分大小写），
	/// 且构造 FolderOnlyItem 前先确认文件仍存在——其 zip 构造函数在文件不存在时会抛 ArgumentException
	/// （zip 被删除/移动 / 大小写后缀如 ".ZIP" 场景）
	/// </summary>
	private static bool IsZipFile(string path) =>
		path.Length >= 4 && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

	/// <summary>
	/// v1.2.9 B4B-01：整段异常隔离。UNC 路径（\server\share）原实现会在 "\server" 处构造
	/// 非法 DirectoryInfo 抛 ArgumentException，且异常沿 DP 回调/绑定链扩散导致导航失败或崩溃；
	/// 另外 zip 段构造等任何异常也不应逃逸。失败时降级为不分段纯文本显示（仅保留 Home 段）
	/// </summary>
	private static void FullPath_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var newPath = (string?)e.NewValue;
		if (newPath == null) {
			return;
		}
		var addressBar = (AddressBar)d;
		var items = addressBar.Items;
		if (newPath == "$Home") {  // 新路径是主页，就清空，只留第一个
			addressBar.Text = "ThisPC".L();
			while (items.Count > 1) {
				items.RemoveAt(items.Count - 1);
			}
			return;
		}
		if (newPath.Length < 3) {
			return;
		}
		try {
			newPath = newPath.Replace('/', '\\');
			if (newPath.Length > 3) {
				newPath = newPath.TrimEnd('\\');
			}
			addressBar.Text = newPath;
			// v1.2.9 B4B-01：UNC 路径显式处理——"\\" 前缀跳过且首段是 "\\server\share"
			// （原实现把 i=0/1 的 "\" 和 "\server" 当分段，后者 new DirectoryInfo 必抛异常）
			var isUnc = newPath.StartsWith("\\\\", StringComparison.Ordinal);
			var uncPrefix = isUnc;  // 尚未跳过 "\\server" 后的第一个分隔符（该分隔符不是段边界）
			var zipPathIndex = -1;
			var n = 1;
			for (var i = 0; i < newPath.Length; i++) {
				if (newPath[i] != '\\') {
					continue;
				}
				if (isUnc) {
					if (i < 2) {
						continue;  // UNC 前缀 "\\"
					}
					if (uncPrefix) {
						uncPrefix = false;
						continue;  // "\\server" 后的分隔符：首段边界在 "share" 之后
					}
				}
				if (i > 0 && newPath[i - 1] == '\\') {
					continue;  // 跳过连续空段（如路径中的重复分隔符）
				}
				// 盘符段保留尾部反斜杠（"C:\"）；UNC 首段不带（"\\server\share"）
				var fullPath = n == 1 && !isUnc ? newPath[..(i + 1)] : newPath[..i];
				if (n < items.Count) {
					if (items[n].FullPath != fullPath) {
						if (n == 1) {
							items[n] = CreateRootItem(fullPath, items[n - 1]);
						} else if (zipPathIndex != -1) {
							items[n] = new FolderOnlyItem(fullPath[..zipPathIndex], fullPath[(zipPathIndex + 1)..], items[n - 1]);
						} else if (IsZipFile(fullPath)) {
							items[n] = new FolderOnlyItem(fullPath, string.Empty, items[n - 1]);
							zipPathIndex = i;
						} else {
							items[n] = new FolderOnlyItem(new DirectoryInfo(fullPath), items[n - 1]);
						}
					} else if (IsZipFile(fullPath)) {
						zipPathIndex = i;
					}
				} else {
					if (n == 1) {
						items.Add(CreateRootItem(fullPath, items[n - 1]));
					} else if (zipPathIndex != -1) {
						items.Add(new FolderOnlyItem(fullPath[..zipPathIndex], fullPath[(zipPathIndex + 1)..], items[n - 1]));
					} else if (IsZipFile(fullPath)) {
						items.Add(new FolderOnlyItem(fullPath, string.Empty, items[n - 1]));
						zipPathIndex = i;
					} else {
						items.Add(new FolderOnlyItem(new DirectoryInfo(fullPath), items[n - 1]));
					}
				}
				n++;
			}
			while (items.Count > n) {
				items.RemoveAt(items.Count - 1);
			}
			addressBar.scrollViewer?.ScrollToRightEnd();
			// v1.2.9 B4B-39：末段补全原实现同步执行 File.Exists/Directory.Exists，
			// 网络路径下会阻塞 UI 线程；改为 Dispatcher Background 优先级延迟执行
			ScheduleLeafItem(addressBar, newPath, zipPathIndex, n);
		} catch (Exception ex) {
			// v1.2.9 B4B-01：降级为不分段纯文本显示（仅保留 Home 段），杜绝异常沿绑定链扩散
			App.Log("[AddressBar] 地址分段失败，已降级为纯文本显示：" + newPath + "\r\n" + ex);
			addressBar.Text = newPath;
			while (items.Count > 1) {
				items.RemoveAt(items.Count - 1);
			}
			addressBar.scrollViewer?.ScrollToRightEnd();
		}
	}

	/// <summary>
	/// v1.2.9 B4B-39：地址末段（leaf）补全。
	/// 原实现直接在 DP 回调里做 Directory.Exists/File.Exists 同步 IO——访问网络路径（UNC/映射盘）时
	/// 会阻塞 UI 线程数秒。改投递到 Dispatcher Background 优先级（让位于输入/渲染）执行，
	/// 执行前复核 FullPath 未被后续导航改写，避免把陈旧末段补到新路径上
	/// </summary>
	private static void ScheduleLeafItem(AddressBar addressBar, string newPath, int zipPathIndex, int n) {
		if (newPath.Length <= 3) {
			return;
		}
		addressBar.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => {
			try {
				if (!string.Equals(NormalizePath(addressBar.FullPath), newPath, StringComparison.OrdinalIgnoreCase)) {
					return;  // 期间发生了新导航：本次补段作废
				}
				var items = addressBar.Items;
				if (items.Count == 0) {
					return;
				}
				FolderOnlyItem? leaf = null;
				if (zipPathIndex != -1) {
					leaf = new FolderOnlyItem(newPath[..zipPathIndex], newPath[(zipPathIndex + 1)..], items[n - 1]);
				} else if (IsZipFile(newPath)) {
					leaf = new FolderOnlyItem(newPath, string.Empty, items[^1]);
				} else if (Directory.Exists(newPath)) {
					leaf = new FolderOnlyItem(new DirectoryInfo(newPath), items[^1]);
				}
				// 长路径→短路径时 items 已截断，叶子与最后一段相同（如 C:\Windows\System32→C:\Windows 出现重复 Windows）则不再添加
				if (leaf != null && items[^1].FullPath != leaf.FullPath) {
					items.Add(leaf);
					addressBar.scrollViewer?.ScrollToRightEnd();
				}
			} catch (Exception ex) {
				App.Log("[AddressBar] 地址末段补全失败：" + newPath + "\r\n" + ex);
			}
		}));
	}

	/// <summary>
	/// 路径归一化（与 FullPath_OnChanged 内的处理一致），用于延迟补段前的"路径未变"复核
	/// </summary>
	private static string? NormalizePath(string? path) {
		if (path == null) {
			return null;
		}
		var normalized = path.Replace('/', '\\');
		return normalized.Length > 3 ? normalized.TrimEnd('\\') : normalized;
	}

	/// <summary>
	/// v1.2.19（M5）：Tab 键路径补全——"部分路径 + Tab"补全为磁盘上匹配的第一个子目录
	/// （输入以分隔符结尾时补全该目录下的第一个子目录）；无匹配时保持原样、不拦截按键。
	/// 键盘流辅助（命令行习惯）；不做下拉建议列表。
	/// </summary>
	/// <summary>v1.4.7（PF-032）：Tab 补全代次号——快速连按 / 文本变化时丢弃过期枚举结果</summary>
	private int completeGeneration;

	protected override async void OnPreviewKeyDown(KeyEventArgs e) {
		base.OnPreviewKeyDown(e);
		if (e.Key != Key.Tab || e.Handled || string.IsNullOrWhiteSpace(Text)) {
			return;
		}
		// v1.4.7（PF-032）：路径枚举 + 排序可能耗时（大目录/UNC 可达秒级）——移入后台线程执行，
		// 完成回 UI 线程校验代次与文本未变后再回填（原实现 UI 线程同步枚举，快速输入时会卡顿）。
		// Tab 在等待期间即拦截：地址栏中 Tab 的语义是路径补全，不切换焦点。
		e.Handled = true;
		var input = Text;
		var generation = ++completeGeneration;
		string? completed;
		try {
			completed = await System.Threading.Tasks.Task.Run(() => TryCompletePath(input));
		} catch (Exception ex) {
			App.Log("[AddressBar] 路径补全失败: " + ex.Message);
			return;
		}
		if (generation != completeGeneration || !string.Equals(Text, input, StringComparison.Ordinal)) {
			return;  // 已有更新的 Tab 请求，或用户已改动文本：丢弃过期结果
		}
		if (completed != null && completed != Text) {
			Text = completed;
			CaretIndex = Text.Length;
		}
	}

	/// <summary>
	/// v1.2.19（M5）：路径补全核心——返回补全后的路径（带尾分隔符）；无法补全返回 null。
	/// 只补全目录（地址栏用于导航）；枚举/IO 异常（网络路径、权限、非法字符）静默失败。
	/// </summary>
	private static string? TryCompletePath(string input) {
		try {
			string searchDir;
			string prefix;
			if (input.EndsWith('\\') || input.EndsWith('/')) {
				searchDir = input;
				prefix = string.Empty;
			} else {
				searchDir = Path.GetDirectoryName(input) ?? string.Empty;
				prefix = Path.GetFileName(input);
				if (searchDir.Length == 2 && searchDir[1] == ':') {
					searchDir += "\\";   // "C:" → "C:\"
				}
			}
			if (string.IsNullOrEmpty(searchDir) || !Directory.Exists(searchDir)) {
				return null;
			}
			var match = Directory.EnumerateDirectories(searchDir)
				.Select(path => Path.GetFileName(path))
				.Where(name => !string.IsNullOrEmpty(name) && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
				.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
				.FirstOrDefault();
			return match == null ? null : Path.Combine(searchDir, match) + "\\";
		} catch {
			return null;
		}
	}
}