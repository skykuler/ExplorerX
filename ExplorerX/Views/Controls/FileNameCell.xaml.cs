using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ExplorerX.Views.Controls;

/// <summary>
/// v1.2.12：文件名的"内联编辑"单元格——Windows 内置风格原地重命名的载体。
///
/// 显示态为模板注入的 <see cref="DisplayContent"/>（各视图原有的 TextBlock，
/// 样式与绑定原样保留）；编辑态切换为 <see cref="RenameTextBox"/>（与旧弹窗同一控件、
/// 同一文件名校验规则 FileNameVerifyFunc）。
///
/// 与 <see cref="ExplorerX.ViewModels.FileTabViewModel"/> 的 BeginRename/CommitRename/
/// CancelRename 配合：Enter 与失焦 = 确认、Esc = 取消（Windows 行为），
/// 通过冒泡路由事件 Committed / Cancelled 通知宿主（FileListView 统一转发到 ViewModel）。
///
/// 校验失败（非法文件名）时不提交，保持编辑态（等价旧弹窗的"确定"按钮禁用）。
/// </summary>
public partial class FileNameCell : UserControl {
	#region 路由事件：Committed / Cancelled

	public static readonly RoutedEvent CommittedEvent = EventManager.RegisterRoutedEvent(
		"Committed", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(FileNameCell));

	public static readonly RoutedEvent CancelledEvent = EventManager.RegisterRoutedEvent(
		"Cancelled", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(FileNameCell));

	public event RoutedEventHandler Committed {
		add => AddHandler(CommittedEvent, value);
		remove => RemoveHandler(CommittedEvent, value);
	}

	public event RoutedEventHandler Cancelled {
		add => AddHandler(CancelledEvent, value);
		remove => RemoveHandler(CancelledEvent, value);
	}

	private void RaiseCommitted() => RaiseEvent(new RoutedEventArgs(CommittedEvent, this));

	private void RaiseCancelled() => RaiseEvent(new RoutedEventArgs(CancelledEvent, this));

	#endregion

	#region 依赖属性

	public static readonly DependencyProperty DisplayContentProperty = DependencyProperty.Register(
		nameof(DisplayContent), typeof(object), typeof(FileNameCell), new PropertyMetadata(default(object)));

	/// <summary>
	/// 显示态内容（各视图原有的 TextBlock 等元素；其 DataContext 继承自本单元格 = 文件项）
	/// </summary>
	public object? DisplayContent {
		get => GetValue(DisplayContentProperty);
		set => SetValue(DisplayContentProperty, value);
	}

	public static readonly DependencyProperty IsRenamingProperty = DependencyProperty.Register(
		nameof(IsRenaming), typeof(bool), typeof(FileNameCell),
		new PropertyMetadata(default(bool), OnIsRenamingChanged));

	/// <summary>是否处于内联编辑态（双向绑定到 FileListViewItem.IsRenaming）</summary>
	public bool IsRenaming {
		get => (bool)GetValue(IsRenamingProperty);
		set => SetValue(IsRenamingProperty, value);
	}

	public static readonly DependencyProperty RenameTextProperty = DependencyProperty.Register(
		nameof(RenameText), typeof(string), typeof(FileNameCell), new PropertyMetadata(default(string)));

	/// <summary>编辑中的文本（双向绑定到 FileListViewItem.RenameText）</summary>
	public string? RenameText {
		get => (string?)GetValue(RenameTextProperty);
		set => SetValue(RenameTextProperty, value);
	}

	public static readonly DependencyProperty SelectLengthProperty = DependencyProperty.Register(
		nameof(SelectLength), typeof(int), typeof(FileNameCell), new PropertyMetadata(-1));

	/// <summary>
	/// 进入编辑时的选中长度（-1 = 全选；文件为主名部分长度，不含扩展名）
	/// </summary>
	public int SelectLength {
		get => (int)GetValue(SelectLengthProperty);
		set => SetValue(SelectLengthProperty, value);
	}

	#endregion

	public FileNameCell() {
		InitializeComponent();
		Editor.PreviewKeyDown += OnEditorPreviewKeyDown;
		Editor.LostFocus += OnEditorLostFocus;
		// v1.2.24（根因修复）：记录"最近一次鼠标按下是否落在编辑框内"。
		// 用于 LostFocus 判定：点击编辑框内部也会失焦（焦点被行容器接管），此时不应提交。
		// 用按下事件的**相对编辑器坐标**判定 —— 不依赖屏幕坐标/DPI/虚拟化位置（这些实测均不可靠）。
		PreviewMouseDown += OnCellPreviewMouseDown;
		// 编辑器从隐藏变为可见的瞬间聚焦 + 选中：此时可见性切换已生效、文本绑定已传播，
		// 比在 IsRenaming 变更回调里直接 Focus 更可靠
		Editor.IsVisibleChanged += (_, e) => {
			if (e.NewValue is true) {
				FocusAndSelect();
			}
		};
	}

	private bool lastMouseDownInsideEditor;
	private DateTimeOffset lastMouseDownInsideEditorTime;

	/// <summary>
	/// v1.2.25：给定鼠标事件，判断该事件位置是否落在本单元格的编辑器内（仅编辑态有效）。
	/// 供 FileListView 在 PreviewMouseDown 最外层判断"点击是否发生在重命名编辑框内"——
	/// 命中时列表必须完全让路（不抢焦点、不判双击），否则编辑框会失焦关闭或误触发打开文件。
	/// 用本单元格内"相对编辑器"的坐标判定：不依赖屏幕坐标/DPI/虚拟化位置。
	/// </summary>
	public bool IsEditorHit(MouseButtonEventArgs e) {
		if (!IsRenaming || !Editor.IsVisible) {
			return false;
		}
		try {
			var p = e.GetPosition(Editor);
			return p.X >= 0 && p.Y >= 0 && p.X <= Editor.ActualWidth && p.Y <= Editor.ActualHeight;
		} catch {
			return false;
		}
	}

	private void OnCellPreviewMouseDown(object sender, MouseButtonEventArgs e) {
		try {
			var p = e.GetPosition(Editor);
			lastMouseDownInsideEditor = IsRenaming
				&& Editor.IsVisible
				&& p.X >= 0 && p.Y >= 0 && p.X <= Editor.ActualWidth && p.Y <= Editor.ActualHeight;
			if (lastMouseDownInsideEditor) {
				lastMouseDownInsideEditorTime = DateTimeOffset.Now;
				if (e.ChangedButton == MouseButton.Left) {
					PositionCaretAtPoint(p, e.ClickCount);
				}
			}
		} catch {
			lastMouseDownInsideEditor = false;
		}
	}

	/// <summary>
	/// v1.2.25：把光标显式定位到"点在编辑框内"的位置（Windows 行为：点哪改哪）。
	/// 背景：实测点击编辑框文字时，TextBox 自身的鼠标定位不生效——进入编辑时的"全选主名"
	/// 状态在点击后保持不变（像素级对比：点击前后仅差光标闪烁相位），用户因此无法把光标
	/// 放到想改的位置。这里在单元格层用标准 API 直接定位，单击与拖动均以点击处为起点；
	/// 双击（ClickCount≥2）不干预，保留 TextBox 的"双击选词"行为。
	/// </summary>
	private void PositionCaretAtPoint(Point pointInEditor, int clickCount) {
		if (clickCount != 1) {
			return;
		}
		try {
			var index = Editor.GetCharacterIndexFromPoint(pointInEditor, true);
			if (index >= 0) {
				Editor.Select(index, 0);
			}
		} catch {
			// 定位失败不影响编辑框可用性（用户仍可键盘操作）
		}
	}

	/// <summary>
	/// 编辑器是否持有键盘焦点。供 FileListView 判断"编辑中用户滚动"（仅在已聚焦时提交，
	/// 避免被进入编辑时程序触发的滚动——ScrollIntoView——误提交）
	/// </summary>
	public bool IsEditorFocused => Editor.IsKeyboardFocusWithin;

	/// <summary>
	/// v1.4.3：供宿主（FileListView.EnsureRenameEditorFocus）在"新建后自动进入编辑"路径中
	/// 做焦点兜底——处于编辑态且编辑框已可见、但尚未持有键盘焦点时，重新聚焦并按进入范围全选。
	/// 兜底场景：编辑框首次聚焦与"菜单关闭焦点恢复/容器延迟生成"竞态时首次聚焦被覆盖
	/// </summary>
	public void FocusEditorIfNotFocused() {
		if (IsRenaming && Editor.IsVisible && !Editor.IsKeyboardFocusWithin) {
			FocusAndSelect();
		}
	}

	private static void OnIsRenamingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		if (d is not FileNameCell cell) {
			return;
		}
		if ((bool)e.NewValue) {
			cell.DisplayHost.Visibility = Visibility.Collapsed;
			cell.Editor.Visibility = Visibility.Visible;
			// 兜底：若可见性切换已完成未触发 IsVisibleChanged（如容器重建时 IsRenaming 已为 true、
			// 元素初始可见），补一次聚焦；已在编辑器内则不重复抢焦点
			cell.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => {
				if (cell.IsRenaming && !cell.Editor.IsKeyboardFocusWithin) {
					cell.FocusAndSelect();
				}
			});
		} else {
			cell.DisplayHost.Visibility = Visibility.Visible;
			cell.Editor.Visibility = Visibility.Collapsed;
		}
	}

	private void FocusAndSelect() {
		// 文本兜底：正常路径下 RenameText 已在 BeginRename 中赋值并经绑定传播到 Editor；
		// 若传播尚未完成而先触发了可见性变化，这里补一次，确保选中范围计算正确
		if (RenameText != null && Editor.Text != RenameText) {
			Editor.Text = RenameText;
		}
		try {
			Editor.Focus();
			var len = SelectLength >= 0 && SelectLength <= Editor.Text.Length ? SelectLength : Editor.Text.Length;
			Editor.Select(0, len);
		} catch (Exception) {
			// 焦点/选中失败不影响编辑框可用性（用户可自行点击输入框）；与旧弹窗的同类兜底一致
		}
	}

	private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e) {
		switch (e.Key) {
		case Key.Enter:
			e.Handled = true;
			// 校验不通过（非法文件名）：不提交、保持编辑态，用户修改后再回车
			if (Editor.IsError) {
				return;
			}
			RaiseCommitted();
			break;
		case Key.Escape:
			e.Handled = true;
			RaiseCancelled();
			break;
		}
	}

	private void OnEditorLostFocus(object sender, RoutedEventArgs e) {
		// 失焦 = 确认（Windows 行为：点击别处完成重命名）。
		// Enter/Esc 路径会先改变 IsRenaming，此处检查避免重复触发
		if (!IsRenaming) {
			return;
		}
		// v1.2.24（用户反馈修复）：点击编辑框内部（如点击文字定位光标 / 重新选择）同样会触发 LostFocus ——
		// 点击使焦点被列表项短暂接管，原实现无条件提交 → 用户"点一下文字，编辑框就没了"。
		// 处理：延迟到焦点迁移完成后判断 —— 鼠标仍悬停在编辑器上（=内部点击）或焦点已回到编辑器，一律不提交，
		// 交回 TextBox 自身的点击聚焦逻辑；仅当"点击别处/键盘切走"（鼠标不在编辑器上）才提交。
		// BeginInvoke 延迟提交仍是幂等的：首个回调执行后 IsRenaming 即已变化，其余回调直接返回。
		// v1.2.24（用户反馈修复）：判断此次失焦是否由"点击编辑框内部"引起。
		// 点击编辑框内部（定位光标）时，行容器会接管键盘焦点 → 此处收到 LostFocus；
		// 原实现无条件提交，表现为"点一下文字，编辑框就没了"。
		// 双重判定（任一命中即不提交）：
		//   ① lastMouseDownInsideEditor —— 最近一次鼠标按下落在编辑框内（相对坐标判定，不受 DPI/虚拟化影响）；
		//   ② 键盘焦点仍落在本单元格所在行（ListViewItem）内 —— 属行内交互而非"点击别处"。
		// 延迟到 Input 优先级执行：等焦点迁移完成后再判断，且保证 Enter/Esc 路径先改变 IsRenaming（幂等）。
		// v1.2.25（用户反馈修复）：判断此次失焦是否由"点击编辑框内部"引起。
		// 点击编辑框内部（定位光标 / 重新选择文本）时，焦点可能被行容器或列表控件短暂接管 → 此处收到 LostFocus；
		// 原实现无条件提交，表现为"点一下文字，编辑框就没了"。
		// 双重判定（任一命中即不提交）：
		//   ① WasJustClickedInsideEditor —— 鼠标此刻仍在编辑器内，且 400ms 内有过"框内按下"
		//      （带时间窗，避免旧标记残留：在框内点过后再点其他文件时鼠标已移出，不再误判）；
		//   ② 键盘焦点仍落在本单元格所在行（ListViewItem）内 —— 属行内交互而非"点击别处"。
		// 延迟到 Input 优先级执行：等焦点迁移完成后再判断，且保证 Enter/Esc 路径先改变 IsRenaming（幂等）。
		Dispatcher.BeginInvoke(DispatcherPriority.Input, () => {
			if (!IsRenaming || Editor.IsKeyboardFocusWithin) {
				return;
			}
			if (WasJustClickedInsideEditor()) {
				return;
			}
			var thisRow = FindAncestorRow(this);
			var focusedRow = Keyboard.FocusedElement is DependencyObject focusObj ? FindAncestorRow(focusObj) : null;
			if (thisRow != null && ReferenceEquals(thisRow, focusedRow)) {
				return;
			}
			if (Editor.IsError) {
				// 失焦时仍非法：按取消处理（等价旧弹窗直接关闭不提交），避免留下无法提交的编辑态
				RaiseCancelled();
			} else {
				RaiseCommitted();
			}
		});
	}

	/// <summary>
	/// v1.2.25：是否"刚在编辑器内部点击过"（鼠标此刻仍在编辑器内 + 400ms 内有过框内按下）。
	/// 单凭"上次按下在框内"这一历史标记不足以判定——点击其他文件时该标记不会在本单元格刷新，
	/// 会造成编辑框无法提交；因此这里加入时间窗与"鼠标当前位置"双重约束。
	/// </summary>
	private bool WasJustClickedInsideEditor() {
		if (!lastMouseDownInsideEditor) {
			return false;
		}
		if ((DateTimeOffset.Now - lastMouseDownInsideEditorTime).TotalMilliseconds >= 400) {
			return false;
		}
		try {
			var p = Mouse.GetPosition(Editor);
			return p.X >= 0 && p.Y >= 0 && p.X <= Editor.ActualWidth && p.Y <= Editor.ActualHeight;
		} catch {
			return false;
		}
	}

	/// <summary>
	/// v1.2.24：从任意元素向上查找所属的 ListViewItem（行容器）。找不到返回 null。
	/// 用于"失焦提交"判定：焦点是否仍在本行内（见 OnEditorLostFocus）。
	/// </summary>
	private static System.Windows.Controls.ListViewItem? FindAncestorRow(DependencyObject element) {
		var current = element;
		while (current != null) {
			if (current is System.Windows.Controls.ListViewItem row) {
				return row;
			}
			try {
				current = System.Windows.Media.VisualTreeHelper.GetParent(current);
			} catch {
				return null;
			}
		}
		return null;
	}
}
