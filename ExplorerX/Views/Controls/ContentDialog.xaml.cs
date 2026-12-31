using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ExplorerX.Utils;

namespace ExplorerX.Views.Controls; 

/// <summary>
/// 类似UWP的全窗口弹窗
/// </summary>
public partial class ContentDialog {
	public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
		nameof(Title), typeof(string), typeof(ContentDialog), new PropertyMetadata(default(string)));

	public string? Title {
		get => (string)GetValue(TitleProperty);
		set => SetValue(TitleProperty, value);
	}

	public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(
		nameof(Content), typeof(object), typeof(ContentDialog), new PropertyMetadata(default(object)));

	public object Content {
		get => GetValue(ContentProperty);
		set {
			if (value is string s) {
				rawContent = s;  // 保留原始文本：Content 被包装成 ScrollViewer 后 Ctrl+C 无法用 is string 取回
				// 套一层文本框
				SetValue(ContentProperty, new ScrollViewer {
					Content = new TextBlock {
						Text = s,
						TextWrapping = TextWrapping.Wrap,
						MaxWidth = 600,
						FontSize = 14
					},
					HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
				});
			} else {
				rawContent = null;
				SetValue(ContentProperty, value);
			}
		}
	}

	private string? rawContent;

	public static readonly DependencyProperty PrimaryButtonTextProperty = DependencyProperty.Register(
		nameof(PrimaryButtonText), typeof(string), typeof(ContentDialog), new PropertyMetadata(default(string), PrimaryButtonText_OnChanged));

	private static void PrimaryButtonText_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var cd = (ContentDialog)d;
		if (e.NewValue == null && cd.SecondaryButtonText == null && cd.CancelButtonText == null) {
			cd.PrimaryButtonText = "Ok".L();
		}
	}

	public string? PrimaryButtonText {
		get => (string)GetValue(PrimaryButtonTextProperty);
		set => SetValue(PrimaryButtonTextProperty, value);
	}

	public static readonly DependencyProperty PrimaryButtonCommandProperty = DependencyProperty.Register(
		nameof(PrimaryButtonCommand), typeof(ICommand), typeof(ContentDialog), new PropertyMetadata(default(ICommand)));

	/// <summary>
	/// 会传入CancelEventArgs，可取消关闭事件
	/// </summary>
	public ICommand? PrimaryButtonCommand {
		get => (ICommand)GetValue(PrimaryButtonCommandProperty);
		set => SetValue(PrimaryButtonCommandProperty, value);
	}

	public static readonly DependencyProperty IsPrimaryButtonEnabledProperty = DependencyProperty.Register(
		nameof(IsPrimaryButtonEnabled), typeof(bool), typeof(ContentDialog), new PropertyMetadata(true));

	public bool IsPrimaryButtonEnabled {
		get => (bool)GetValue(IsPrimaryButtonEnabledProperty);
		set => SetValue(IsPrimaryButtonEnabledProperty, value);
	}

	public static readonly DependencyProperty SecondaryButtonTextProperty = DependencyProperty.Register(
		nameof(SecondaryButtonText), typeof(string), typeof(ContentDialog), new PropertyMetadata(default(string), SecondaryButtonText_OnChanged));

	private static void SecondaryButtonText_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var cd = (ContentDialog)d;
		cd.SecondaryButton.Margin = e.NewValue == null ? new Thickness() : new Thickness(0, 0, 10, 0);
	}

	public string? SecondaryButtonText {
		get => (string)GetValue(SecondaryButtonTextProperty);
		set => SetValue(SecondaryButtonTextProperty, value);
	}

	public static readonly DependencyProperty SecondaryButtonCommandProperty = DependencyProperty.Register(
		nameof(SecondaryButtonCommand), typeof(ICommand), typeof(ContentDialog), new PropertyMetadata(default(ICommand)));

	public ICommand? SecondaryButtonCommand {
		get => (ICommand)GetValue(SecondaryButtonCommandProperty);
		set => SetValue(SecondaryButtonCommandProperty, value);
	}

	public static readonly DependencyProperty CancelButtonTextProperty = DependencyProperty.Register(
		nameof(CancelButtonText), typeof(string), typeof(ContentDialog), new PropertyMetadata(default(string), CancelButtonText_OnChanged));

	private static void CancelButtonText_OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
		var cd = (ContentDialog)d;
		cd.PrimaryButton.Margin = e.NewValue == null ? new Thickness() : new Thickness(0, 0, 10, 0);
	}

	public string? CancelButtonText {
		get => (string?)GetValue(CancelButtonTextProperty);
		set => SetValue(CancelButtonTextProperty, value);
	}

	public static readonly DependencyProperty CancelButtonCommandProperty = DependencyProperty.Register(
		nameof(CancelButtonCommand), typeof(ICommand), typeof(ContentDialog), new PropertyMetadata(default(ICommand)));

	public ICommand? CancelButtonCommand {
		get => (ICommand)GetValue(CancelButtonCommandProperty);
		set => SetValue(CancelButtonCommandProperty, value);
	}

	public event Action? Shown;

	private MainWindow? owner;
	private readonly DispatcherFrame dispatcherFrame;
	private ContentDialogResult result;

	public ContentDialog() {
		dispatcherFrame = new DispatcherFrame();

		DataContext = this;
		Loaded += OnLoaded;
		InitializeComponent();
	}

	private void OnLoaded(object sender, RoutedEventArgs e) {
		if (SecondaryButtonText == null && CancelButtonText == null) {
			PrimaryButtonText ??= "Ok".L();
			PrimaryButton.SetValue(DockPanel.DockProperty, Dock.Right);
		}
		if (CancelButtonText != null) {
			SecondaryButton.Margin = new Thickness(0, 0, 10, 0);
		}
		if (SecondaryButtonText != null || CancelButtonText != null) {
			PrimaryButton.Margin = new Thickness(0, 0, 10, 0);
		}
	}

	private void ContentDialogPrimaryButton_OnClick(object sender, RoutedEventArgs e) {
		e.Handled = true;
		result = ContentDialogResult.Primary;
		if (PrimaryButtonCommand != null) {
			var cancel = new CancelEventArgs();
			PrimaryButtonCommand.Execute(cancel);
			if (cancel.Cancel) {
				return;
			}
		}
		Close();
	}

	private void ContentDialogSecondaryButton_OnClick(object sender, RoutedEventArgs e) {
		e.Handled = true;
		result = ContentDialogResult.Secondary;
		if (SecondaryButtonCommand != null) {
			var cancel = new CancelEventArgs();
			SecondaryButtonCommand.Execute(cancel);
			if (cancel.Cancel) {
				return;
			}
		}
		Close();
	}

	private void ContentDialogCancelButton_OnClick(object sender, RoutedEventArgs e) {
		e.Handled = true;
		result = ContentDialogResult.Cancel;
		if (CancelButtonCommand != null) {
			var cancel = new CancelEventArgs();
			CancelButtonCommand.Execute(cancel);
			if (cancel.Cancel) {
				return;
			}
		}
		Close();
	}

	public ContentDialogResult Show(MainWindow owner) {
		this.owner = owner;
		owner.RootPanel.Children.Add(this);
		Opacity = 1d;
		ScaleTf.ScaleX = 1d;
		ScaleTf.ScaleY = 1d;
		ContentPresenter.Focus();
		// v1.2.9 B4B-27：先置 Continue=true 再触发 Shown——
		// 原顺序下订阅者若在 Shown 内立即 Close()（Close 会置 Continue=false），
		// 随后的 Continue=true 会把它复位，PushFrame 永久阻塞 UI
		dispatcherFrame.Continue = true;
		Shown?.Invoke();
		Dispatcher.PushFrame(dispatcherFrame);
		return result;
	}

	public ContentDialogResult Show() {
		var owner = MainWindow.FocusedWindow;
		if (owner == null) {
			throw new ArgumentNullException();
		}
		return Show(owner);
	}

	/// <summary>
	/// 弹出一个带有默认操作的对话框（下次不再提示）
	/// 如果用户已经指定了默认操作，就直接返回true
	/// </summary>
	/// <param name="msg"></param>
	/// <param name="caption"></param>
	/// <param name="settingsKey"></param>
	/// <param name="ownerWindow"></param>
	/// <returns></returns>
	public static bool ShowWithDefault(string settingsKey, string msg, string? caption = null, MainWindow? ownerWindow = null) {
		if (Settings.Current[settingsKey].AsBoolean()) {
			return true;
		}
		if (MainWindow.FocusedWindow == null) {
			throw new InvalidOperationException("No MainWindow is shown.");
		}
		var content = new ContentDialogContentWithCheckBox {
			Content = msg
		};
		var result = new ContentDialog {
			Title = caption ?? "Tip".L(),
			Content = content,
			PrimaryButtonText = "Ok".L(),
			CancelButtonText = "Cancel".L()
		}.Show(ownerWindow ?? MainWindow.FocusedWindow);
		if (result == ContentDialogResult.Primary) {
			if (content.IsChecked) {
				Settings.Current[settingsKey].Value = true;
			}
			return true;
		}
		return false;
	}

	public static ContentDialogResult Ask(string msg, string? caption = null, MainWindow? ownerWindow = null) {
		if (MainWindow.FocusedWindow == null) {
			throw new InvalidOperationException("No MainWindow is shown.");
		}
		return new ContentDialog {
			Title = caption ?? "Question".L(),
			Content = msg,
			PrimaryButtonText = "Ok".L(),
			CancelButtonText = "Cancel".L(),
		}.Show(ownerWindow ?? MainWindow.FocusedWindow);
	}

	public static void Error(string msg, string? caption = null, MainWindow? ownerWindow = null) {
		ShowMessage(msg, caption ?? "Error".L(), ownerWindow);
	}

	// v1.4.7（PF-043）：删除零调用的 Information（全树 grep 无任何调用点）

	/// <summary>
	/// 显示提示对话框。
	/// 关键：无主窗口时（后台启动、启动早期等场景）不能抛异常——
	/// 原先直接 throw InvalidOperationException，异常会沿"设置变更 → WPF 绑定链"逃逸，
	/// 而全局异常处理器为 Handled=false，导致整个应用崩溃；后台启动场景 100% 触发。
	/// 此处降级为写日志（信息仍可在 app.log 中查到）。
	/// </summary>
	private static void ShowMessage(string msg, string caption, MainWindow? ownerWindow) {
		try {
			var owner = ownerWindow ?? MainWindow.FocusedWindow;
			if (owner == null) {
				App.Log("[Dialog] 无主窗口，降级为日志输出: [" + caption + "] " + msg);
				return;
			}
			new ContentDialog {
				Title = caption,
				Content = msg,
				PrimaryButtonText = "Ok".L()
			}.Show(owner);
		} catch (Exception e) {
			// 对话框显示失败（窗口正在关闭等）不应让调用方崩溃
			App.Log("[Dialog] 显示对话框失败: " + e.Message + "；原消息: [" + caption + "] " + msg);
		}
	}

	public void Close() {
		dispatcherFrame.Continue = false;
		if (owner != null) {
			owner.RootPanel.Children.Remove(this);
			owner = null;
		}
	}

	protected override void OnKeyDown(KeyEventArgs e) {
		base.OnKeyDown(e);
		if (e.Key == Key.C && e.KeyboardDevice.Modifiers == ModifierKeys.Control) {
			if (rawContent != null) {  // Content 已被包装，用保留的原始字符串
				try {
					Clipboard.SetText(rawContent);
				} catch (Exception ex) {
					// 剪贴板被其他进程占用时 SetText 会抛 COMException（CLIPBRD_E_CANT_OPEN）；
					// 原先未捕获会从按键处理链逃逸导致进程崩溃
					App.Log("[ContentDialog] 复制到剪贴板失败: " + ex.Message);
				}
				e.Handled = true;
			}
		}
	}

	public enum ContentDialogResult {
		Primary,
		Secondary,
		Cancel
	}

	private void ContentDialog_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
		owner?.DragMove();
	}
}