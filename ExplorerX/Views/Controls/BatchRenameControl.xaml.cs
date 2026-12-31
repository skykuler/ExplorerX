using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExplorerX.Command;
using ExplorerX.Models;
using ExplorerX.Models.BatchRename;
using ExplorerX.Utils;
using ExplorerX.Utils.Collections;
using HandyControl.Data;

namespace ExplorerX.Views.Controls;

/// <summary>
/// BatchRename.xaml 的交互逻辑
/// </summary>
internal partial class BatchRenameControl {
	/// <summary>
	/// 需要被重命名的项目
	/// </summary>
	public ConcurrentObservableCollection<BatchRenameItem> Items { get; } = new();

	private readonly FrameworkElement[] dockingTargets;

	/// <summary>
	/// 文本替换
	/// </summary>
	public ConcurrentObservableCollection<ReplaceTextItem> ReplaceTextItems { get; } = new();

	public Shortcut[] Shortcuts => shortcuts ??= new[] {
		// v1.2.9 B4A-68：大小写转换用文化无关版本——文化敏感版在土耳其语等区域会产出意外字符
		//（如 "i".ToUpper() → "İ"），文件名转换必须按固定规则执行
		new Shortcut("Lowercase2Uppercase", s => s.ToUpperInvariant()),
		new Shortcut("Uppercase2Lowercase", s => s.ToLowerInvariant()),
	};

	private Shortcut[]? shortcuts;

	/// <summary>
	/// 是否改变过
	/// </summary>
	private bool isModified;

	/// <summary>
	/// 当前重命名计算任务的 CTS。
	/// 首个任务创建，之后每次编辑替换为新实例；每个实例由它自己的任务在结束时释放（见 StartApplyTask）。
	/// 不用字段初始值：先前用 new() 初始化，首个任务替换后这个初始实例无人释放（纯属浪费）。
	/// </summary>
	private CancellationTokenSource? cts;

	/// <summary>
	/// 用于应用更改到文件列表的Task
	/// </summary>
	private Task? applyTask;

	/// <summary>
	/// 重命名计算任务的版本号：只有最新版本的任务可以写入 ReplacedName。
	/// 防止"旧任务晚到覆盖新结果"——用户快速编辑时，旧任务可能在新任务之后完成，
	/// 把过期规则算出的名字写回列表（预览显示与实际规则不符）。
	/// </summary>
	private int applyVersion;

	/// <summary>
	/// 启动一次重命名计算任务。
	/// 关键点：任务体内必须使用**捕获的局部 token**，不能读可变的 cts 字段——
	/// 新任务替换 cts 后，旧任务会读到新 cts（未被取消）从而继续跑完并覆盖新结果。
	/// </summary>
	/// <param name="body">计算逻辑（参数：取消令牌、本次任务版本号）</param>
	private void StartApplyTask(Action<CancellationToken, int> body) {
		// v1.4.7（PF-033）：立即任务（切 tab / 应用 / 点击类操作）取代尚未触发的防抖预览
		if (applyDebounceTimer != null) {
			applyDebounceTimer.Stop();
			pendingApplyBody = null;
		}
		// 取消上一轮任务。注意旧 CTS 可能已被它自己的任务结束流程释放（见下方 ContinueWith），
		// Cancel 一个已释放的 CTS 会抛 ObjectDisposedException —— 此时旧任务必然已结束，取消已无意义，直接忽略。
		var oldCts = cts;
		if (oldCts != null) {
			try {
				oldCts.Cancel();
			} catch (ObjectDisposedException) {
			}
		}
		var localCts = cts = new CancellationTokenSource();
		var token = localCts.Token;
		var version = ++applyVersion;
		applyTask = Task.Run(() => {
			try {
				body(token, version);
			} catch (OperationCanceledException) {
				// 已被新任务取代：正常流程
			} catch (Exception e) {
				App.Log("[BatchRename] 计算重命名预览失败: " + e.Message);
			}
		}, token);
		// 本次任务的 CTS 随任务生命周期释放。
		// 原先每编辑一次就 new 一个、旧的既不 Cancel 也不 Dispose，令牌上的取消注册与内部
		// 资源全部堆积到 GC 才可能回收。
		// 不在替换处立即释放：旧任务可能仍持有该 token 收尾（CanWrite 读 IsCancellationRequested），
		// 立即 Dispose 存在 ObjectDisposedException 竞态；任务结束后 token 再无使用者，此时释放才安全。
		// 不在任务体内 finally 释放：任务若因取消从未开始执行，finally 不会运行，CTS 就漏释放；
		// ContinueWith 对"完成/取消/出错"的任务都会执行，可保证不漏。
		_ = applyTask.ContinueWith(static (_, state) => ((CancellationTokenSource)state!).Dispose(), localCts,
			CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
	}

	/// <summary>
	/// 写预览名前的校验：只有最新任务且未被取消才可写入
	/// </summary>
	private bool CanWrite(int version, CancellationToken token) =>
		version == Volatile.Read(ref applyVersion) && !token.IsCancellationRequested;

	/// <summary>v1.4.7（PF-033）：预览计算防抖定时器与待执行任务（输入 180ms 内的连续按键合并为一次计算）</summary>
	private DispatcherTimer? applyDebounceTimer;
	private Action<CancellationToken, int>? pendingApplyBody;

	/// <summary>
	/// v1.4.7（PF-033）：防抖启动预览计算——每次按键对全部选中项跑 Regex/逐项赋值，
	/// 5000 项时每键即一次全量后台计算 + 逐项 PropertyChanged 封送；防抖后只在输入停顿 180ms 执行一次。
	/// </summary>
	private void StartApplyTaskDebounced(Action<CancellationToken, int> body) {
		pendingApplyBody = body;
		if (applyDebounceTimer == null) {
			applyDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
			applyDebounceTimer.Tick += (_, _) => {
				applyDebounceTimer!.Stop();
				var pending = pendingApplyBody;
				pendingApplyBody = null;
				if (pending != null) {
					StartApplyTask(pending);
				}
			};
		}
		applyDebounceTimer.Stop();
		applyDebounceTimer.Start();
	}

	private BatchRenameControl(IEnumerable<FileListViewItem> items) {
		Items.AddRange(items.Select(i => new BatchRenameItem(i)));

		AddReplaceTextItem();

		DataContext = this;
		InitializeComponent();

		dockingTargets = new FrameworkElement[] { SimplePanel0, SimplePanel1, SimplePanel2 };
	}

	private void TabControl_OnSelectionChanged(object sender, SelectionChangedEventArgs e) {
		if (isModified) {
			StartApplyTask((token, version) => {
				foreach (var item in Items) {
					if (!CanWrite(version, token)) {
						return;
					}
					item.ReplacedName = item.Item.DisplayText;
				}
			});
			// isModified 复位移到 UI 线程：后台直接写会与用户新编辑竞态（旧任务晚到把标记清回 false，导致切 tab 不重置）
			_ = applyTask!.ContinueWith(_ => isModified = false, TaskScheduler.FromCurrentSynchronizationContext());
		}
		if (DockingTarget != null) {
			DockingTarget.Target = dockingTargets[TabControl.SelectedIndex];
		}
	}

	#region 添加序号

	public static readonly DependencyProperty LeftTextProperty = DependencyProperty.Register(
		nameof(LeftText), typeof(string), typeof(BatchRenameControl), new PropertyMetadata(default(string), Sequence_OnPropertyChanged));

	public string LeftText {
		get => (string)GetValue(LeftTextProperty);
		set => SetValue(LeftTextProperty, value);
	}

	public static readonly DependencyProperty RightTextProperty = DependencyProperty.Register(
		nameof(RightText), typeof(string), typeof(BatchRenameControl), new PropertyMetadata(default(string), Sequence_OnPropertyChanged));

	public string RightText {
		get => (string)GetValue(RightTextProperty);
		set => SetValue(RightTextProperty, value);
	}

	public static readonly DependencyProperty StartingNumberProperty = DependencyProperty.Register(
		nameof(StartingNumber), typeof(string), typeof(BatchRenameControl), new PropertyMetadata("1", Sequence_OnPropertyChanged));

	public string StartingNumber {
		get => (string)GetValue(StartingNumberProperty);
		set => SetValue(StartingNumberProperty, value);
	}

	public static readonly DependencyProperty FixedNumberProperty = DependencyProperty.Register(
		nameof(FixedNumber), typeof(string), typeof(BatchRenameControl), new PropertyMetadata("0", Sequence_OnPropertyChanged));

	public string FixedNumber {
		get => (string)GetValue(FixedNumberProperty);
		set => SetValue(FixedNumberProperty, value);
	}

	private static void Sequence_OnPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		((BatchRenameControl)d).ApplySequenceChange();
	}

	/// <summary>
	/// 应用“添加序号”更改到文件列表
	/// </summary>
	private void ApplySequenceChange() {
		if (!int.TryParse(StartingNumber, out var startingNumber) || startingNumber < 0) {
			return;
		}
		if (!int.TryParse(FixedNumber, out var fixedNumber) || fixedNumber is < 0 or > 16) {
			return;
		}
		var leftText = LeftText;
		var rightText = RightText;
		// v1.4.7（PF-033）：序号输入框每键触发 DP 变更 → 防抖计算预览
		StartApplyTaskDebounced((token, version) => {
			for (var i = 0; i < Items.Count; i++) {
				if (!CanWrite(version, token)) {
					return;
				}
				var item = Items[i];
				item.ReplacedName = leftText + (i + startingNumber).ToString("D" + fixedNumber) + rightText;
			}
		});
		isModified = true;
	}

	#endregion

	#region 文本替换

	/// <summary>
	/// "查找"输入框的正则即时校验（XAML 中 <c>VerifyFunc</c> 绑定到此）。
	/// 背景：ReplaceTextItem.Replace 用正则解释 Left，用户输入非法模式（未闭合的 '['、'(' 等）时
	/// 原先会在后台任务里抛 ArgumentException，被 StartApplyTask 的 catch 记入日志后静默吞掉——
	/// 界面上没有任何提示，用户只看到"改了规则但列表毫无变化"，无法定位原因。
	/// 这里在每次文本变化时用 new Regex 试探：非法则返回失败结果，HandyControl 的 TextBox
	/// 会进入 IsError 状态并以红色文字显示 Message（与文件名输入框的 VerifyFunc 同一套提示机制），
	/// 既是即时反馈，又不会像弹窗那样打断输入。
	/// 注意：只把"非法"显式提示出来，不改变"Left 按正则替换"的既有语义。
	/// </summary>
	public static Func<string, OperationResult<bool>> LeftRegexVerifyFunc { get; } = static left => {
		if (string.IsNullOrEmpty(left)) {
			return OperationResult.Success();  // 空模式合法：等价于不替换
		}
		try {
			_ = new Regex(left);
			return OperationResult.Success();
		} catch (ArgumentException) {
			// Regex 构造失败（语法错误）：显式提示（应用界面只保留中文，故直接用中文字面量）
			return OperationResult.Failed("无效的正则表达式");
		}
	};

	/// <summary>
	/// 执行文本替换
	/// </summary>
	private void DoReplaceText() {
		// v1.4.7（PF-033）：替换规则文本每键触发 Changed → 防抖计算预览
		StartApplyTaskDebounced((token, version) => {
			foreach (var item in Items) {
				if (!CanWrite(version, token)) {
					return;
				}
				item.ReplacedName = ReplaceTextItems.Aggregate(item.Item.DisplayText, (current, replaceTextItem) => replaceTextItem.Replace(current));
			}
		});
		isModified = true;
	}

	private void AddReplaceTextItem() {
		var replaceTextItem = new ReplaceTextItem();
		replaceTextItem.Changed += DoReplaceText;
		ReplaceTextItems.Add(replaceTextItem);
	}

	private void AddReplaceTextItemButton_OnClick(object sender, RoutedEventArgs e) {
		AddReplaceTextItem();
	}

	/// <summary>
	/// 移除一条替换规则并重算预览。
	/// 原先只做 ReplaceTextItems.Remove(...)：不触发 DoReplaceText，
	/// 列表中显示的新名称仍是被删除规则参与过的旧结果，用户会以为删除没生效
	/// （要等下次编辑其它规则时才刷新）。
	/// </summary>
	private void RemoveReplaceTextItemButton_OnClick(object sender, RoutedEventArgs e) {
		ReplaceTextItems.Remove((ReplaceTextItem)((Button)sender).DataContext);
		DoReplaceText();
	}

	#endregion

	#region 快捷操作

	private void ShortcutsCombobox_OnSelectionChanged(object sender, SelectionChangedEventArgs e) {
		if (e.AddedItems.Count > 0) {
			var shortcut = (Shortcut)e.AddedItems[0]!;
			StartApplyTask((token, version) => {
				foreach (var item in Items) {
					if (!CanWrite(version, token)) {
						return;
					}
					item.ReplacedName = shortcut.Func.Invoke(item.Item.DisplayText);
				}
			});
			isModified = true;
		}
		e.Handled = true;
	}

	#endregion

	/// <summary>
	/// 把一项从重命名列表中移除（主列表右侧的"×"按钮）。
	/// 原先该按钮在 XAML 里只有 ToolTip、没有 Click 处理器——点了毫无反应（死按钮），
	/// 用户无法排除不想重命名的文件。这里把对应的 BatchRenameItem 从 Items 中移除，
	/// 列表绑定在 Items 的 AsObservable 视图上，会随即刷新；后续 ApplyRename 也自然不会处理被移除项。
	/// </summary>
	private void RemoveItemButton_OnClick(object sender, RoutedEventArgs e) {
		if (((FrameworkElement)sender).DataContext is BatchRenameItem item) {
			Items.Remove(item);
		}
	}

	/// <summary>
	/// v1.4.7（PF-033）：ApplyRename 的预检段（纯计算 + File.Exists/Directory.Exists 查询，后台线程执行）。
	/// 返回：非法文件名错误（首个命中项）、首个冲突项、拓扑排序后的执行顺序。
	/// HasConflict 从后台线程写入：WPF 对非集合属性的 PropertyChanged 会自动封送回 UI 线程。
	/// 重名预检规则（B4A-11 / v1.2.9 B4B-35 链式改名）保持与原实现一致：
	///   1) 批内两项算出同名 → 整组标红；
	///   2) 与磁盘现有名交叉（排除仅自身大小写差异；"新名 == 批内另一项原名"不算外部冲突）；
	///   3) 依赖图（X 的新名 == Y 的原名 ⇒ Y 先执行）按 Kahn 拓扑排序，有环（A↔B 交换）标红拦截。
	/// </summary>
	private static (string? ProhibitedMessage, BatchRenameItem? ProhibitedItem, BatchRenameItem? FirstConflict, List<BatchRenameItem>? OrderedItems)
		RunRenamePrecheck(List<BatchRenameItem> items) {
		foreach (var item in items) {
			if (FileUtils.IsProhibitedFileName(item.ReplacedName, out var msg)) {
				return (msg, item, null, null);
			}
		}
		foreach (var item in items) {
			item.HasConflict = false;  // 清除上一轮预检的标记，避免用户已修正的红项残留
		}
		// 1. 批内两项算出同名：整组标红（Windows 文件系统大小写不敏感，按 OrdinalIgnoreCase 分组）
		foreach (var group in items.GroupBy(static i => i.ReplacedName, StringComparer.OrdinalIgnoreCase).Where(static g => g.Count() > 1)) {
			foreach (var duplicate in group) {
				duplicate.HasConflict = true;
			}
		}
		// 2. 与磁盘现有名交叉（排除仅自身大小写差异的合法改名；虚拟项（如 zip 内）FullPath
		//    非真实路径，Exists 返回 false，不会误判）。
		//    磁盘上的名字若属于"批内另一项的原名"，该项改名后此名字即被释放——不算外部冲突
		var batchOldNames = new HashSet<string>(items.Select(static i => i.Item.DisplayText), StringComparer.OrdinalIgnoreCase);
		foreach (var item in items) {
			var directory = Path.GetDirectoryName(item.Item.FullPath) ?? string.Empty;
			var newFullPath = Path.Combine(directory, item.ReplacedName);
			var existsOnDisk = !string.Equals(newFullPath, item.Item.FullPath, StringComparison.OrdinalIgnoreCase)
				&& (File.Exists(newFullPath) || Directory.Exists(newFullPath));
			if (existsOnDisk && !batchOldNames.Contains(item.ReplacedName)) {
				item.HasConflict = true;
			}
		}
		// 3. 构建改名依赖图——X 依赖 Y ⇔ X 的新名 == Y 的原名（Y 必须先执行、腾出名字），Kahn 拓扑排序
		var oldNameToItem = new Dictionary<string, BatchRenameItem>(StringComparer.OrdinalIgnoreCase);
		var dependents = new Dictionary<BatchRenameItem, List<BatchRenameItem>>();
		var inDegree = new Dictionary<BatchRenameItem, int>();
		foreach (var item in items) {
			// v1.2.9 V129-05：原名仅大小写不同的两项（Windows 下实为同一名字；zip 内条目等来源可能共存）
			// 在字典中会互相覆盖——TryAdd 失败即检出该组，双方标红
			if (!oldNameToItem.TryAdd(item.Item.DisplayText, item)) {
				item.HasConflict = true;
				oldNameToItem[item.Item.DisplayText].HasConflict = true;
			}
			dependents[item] = new List<BatchRenameItem>();
			inDegree[item] = 0;
		}
		foreach (var item in items) {
			if (oldNameToItem.TryGetValue(item.ReplacedName, out var ownerItem) && !ReferenceEquals(ownerItem, item)) {
				dependents[ownerItem].Add(item);
				inDegree[item]++;
			}
		}
		var ready = new Queue<BatchRenameItem>(items.Where(i => inDegree[i] == 0));
		var orderedItems = new List<BatchRenameItem>(items.Count);
		while (ready.Count > 0) {
			var current = ready.Dequeue();
			orderedItems.Add(current);
			foreach (var dependent in dependents[current]) {
				if (--inDegree[dependent] == 0) {
					ready.Enqueue(dependent);
				}
			}
		}
		if (orderedItems.Count < items.Count) {
			// 环内（及受环阻塞无法定序）的项：顺序改名不能完成（需要临时名），标红阻止整个执行
			foreach (var item in items.Where(i => inDegree[i] > 0)) {
				item.HasConflict = true;
			}
		}
		var firstConflict = items.FirstOrDefault(static i => i.HasConflict);
		return (null, null, firstConflict, orderedItems);
	}

	/// <summary>
	/// 最终应用重命名，如果此时可以关闭，那就返回true；返回false表示不用关闭
	/// </summary>
	/// <param name="owner"></param>
	private async Task<bool> ApplyRename(MainWindow owner) {
		// v1.4.7（PF-033）：若防抖中的预览计算尚未启动（用户输入后 180ms 内就点确定），先立即触发，
		// 否则下面读取的 ReplacedName 是过期预览
		if (pendingApplyBody != null) {
			var pending = pendingApplyBody;
			pendingApplyBody = null;
			applyDebounceTimer?.Stop();
			StartApplyTask(pending);
		}
		if (applyTask is { IsCompleted: false }) {
			await applyTask;  // 如果当前有任务，那就等待任务执行完
		}
		var items = Items.Where(i => i.Item.DisplayText != i.ReplacedName).ToList();
		if (items.Count == 0) {
			// v1.2.9 B4B-33：补 .L()——原先直接把资源键 "#BatchRenameErrorNotModified" 显示给用户
			ContentDialog.Error("#BatchRenameErrorNotModified".L());
			return false;
		}
		// v1.4.7（PF-033）：预检（非法文件名 / 批内重名 / 磁盘交叉 / 依赖拓扑）整段移到后台线程——
		// 5000 项逐项 File.Exists/Directory.Exists 原在 UI 线程同步执行（1 万次 stat，100–500ms 冻结）。
		var precheck = await Task.Run(() => RunRenamePrecheck(items));
		if (precheck.ProhibitedMessage != null) {
			ContentDialog.Error(precheck.ProhibitedMessage);
			if (precheck.ProhibitedItem != null) {
				RenameItemsListBox.ScrollIntoView(precheck.ProhibitedItem);
			}
			return false;
		}
		if (precheck.FirstConflict != null) {
			ContentDialog.Error("#BatchRenameNameConflict".L());
			RenameItemsListBox.ScrollIntoView(precheck.FirstConflict);
			return false;
		}
		var orderedItems = precheck.OrderedItems!;
		var failedList = new List<(string, Exception)>();
		await Task.Run(() => {
			// v1.2.9 B4B-35：按拓扑序执行（依赖项先改名，链式改名不再中途撞占用名）
			foreach (var item in orderedItems) {
				try {
					if (!item.Item.Rename(item.ReplacedName)) {
						failedList.Add((item.Item.FullPath, new OperationCanceledException("Rename was canceled.")));
					}
				} catch (Exception e) {
					failedList.Add((item.Item.FullPath, e));
				}
			}
		});
		var failureDetails = string.Join("\n", failedList.Take(10).Select(f => f.Item1 + ": " + f.Item2.Message));
		new ContentDialog {
			Title = "BatchRenameResult".L(),
			Content = string.Format("#BatchRenameResult".L(), items.Count - failedList.Count, failedList.Count)
				+ (failureDetails.Length == 0 ? "" : "\n" + failureDetails)
		}.Show(owner);
		return true;
	}

	/// <summary>
	/// 在ContentDialog中展示
	/// </summary>
	/// <param name="items"></param>
	/// <param name="owner"></param>
	public static void Show(IEnumerable<FileListViewItem> items, MainWindow owner) {
		var brc = new BatchRenameControl(items);
		ContentDialog? dialog = null;
		var isApplying = false;
		var command = new SimpleCommand(e => {
			// The dialog checks Cancel synchronously after Execute returns. Keep it open
			// until validation and the background rename have both completed.
			((CancelEventArgs)e!).Cancel = true;
			if (isApplying) {
				return;
			}
			isApplying = true;
			dialog!.IsPrimaryButtonEnabled = false;
			_ = ApplyAndCloseAsync();
		});
		async Task ApplyAndCloseAsync() {
			try {
				if (await brc.ApplyRename(owner)) {
					dialog!.Close();
				}
			} catch (Exception ex) {
				App.Log("[BatchRename] 执行失败: " + ex);
				ContentDialog.Error(ex.Message);
			} finally {
				isApplying = false;
				if (dialog != null) {
					dialog.IsPrimaryButtonEnabled = true;
				}
			}
		}
		dialog = new ContentDialog {
			Title = "BatchRename".L(),
			Content = brc,
			PrimaryButtonText = "Ok".L(),
			PrimaryButtonCommand = command,
			CancelButtonCommand = new SimpleCommand(e => ((CancelEventArgs)e!).Cancel = isApplying),
			CancelButtonText = "Cancel".L()
		};
		dialog.Show(owner);
	}
}
