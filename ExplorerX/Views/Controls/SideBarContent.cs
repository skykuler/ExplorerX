using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using ExplorerX.Converter;
using TextBox = System.Windows.Controls.TextBox;

namespace ExplorerX.Views.Controls;

[TemplatePart(Name = SearchToggleButtonKey, Type = typeof(ToggleButton))]
[TemplatePart(Name = SearchTextBoxKey, Type = typeof(TextBox))]
[TemplatePart(Name = DragAreaKey, Type = typeof(ContentPresenter))]
[TemplatePart(Name = DragTipPanelKey, Type = typeof(ContentPresenter))]
public class SideBarContent : Control {
	public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
		nameof(Header), typeof(string), typeof(SideBarContent), new PropertyMetadata(default(string)));

	public string Header {
		get => (string)GetValue(HeaderProperty);
		set => SetValue(HeaderProperty, value);
	}

	public static readonly DependencyProperty HeaderContentProperty = DependencyProperty.Register(
		nameof(HeaderContent), typeof(object), typeof(SideBarContent), new PropertyMetadata(default(object)));

	public object HeaderContent {
		get => GetValue(HeaderContentProperty);
		set => SetValue(HeaderContentProperty, value);
	}

	public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(
		nameof(Content), typeof(ItemsControl), typeof(SideBarContent), new PropertyMetadata(default(ItemsControl)));

	public ItemsControl Content {
		get => (ItemsControl)GetValue(ContentProperty);
		set => SetValue(ContentProperty, value);
	}

	public static readonly DependencyProperty ShowSearchButtonProperty = DependencyProperty.Register(
		nameof(ShowSearchButton), typeof(bool), typeof(SideBarContent), new PropertyMetadata(true));

	/// <summary>
	/// 是否显示搜索按钮
	/// </summary>
	public bool ShowSearchButton {
		get => (bool)GetValue(ShowSearchButtonProperty);
		set => SetValue(ShowSearchButtonProperty, value);
	}

	public static readonly DependencyProperty DragTipProperty = DependencyProperty.Register(
		nameof(DragTip), typeof(object), typeof(SideBarContent), new PropertyMetadata(default(object)));

	public object DragTip {
		get => GetValue(DragTipProperty);
		set => SetValue(DragTipProperty, value);
	}

	public static readonly DependencyProperty FilterProperty = DependencyProperty.Register(
		nameof(Filter), typeof(StringFilter2VisibilityConverter), typeof(SideBarContent), new PropertyMetadata(default(StringFilter2VisibilityConverter)));

	public StringFilter2VisibilityConverter Filter {
		get => (StringFilter2VisibilityConverter)GetValue(FilterProperty);
		set => SetValue(FilterProperty, value);
	}

	// v1.2.9 B4B-36：原 public event Action<string[]>? FileDrop 与 DragArea_OnDrop 中的 Invoke
	// 已删除——唯一订阅者（回收站侧边栏 RecycleBinSideBarContent_OnFileDrop）随 v1.2.8 回收站移除而消失，
	// 属死事件：拖文件到侧边栏只会播动画、无任何操作

	private const string SearchTextBoxKey = "SearchTextBox";
	private const string SearchToggleButtonKey = "SearchToggleButton";
	private const string DragAreaKey = "DragArea";
	private const string DragTipPanelKey = "DragTipPanel";

	private TextBox? searchTextBox;
	private ContentPresenter? dragTipPanel;

	public SideBarContent() {
		DataContext = this;
	}

	public override void OnApplyTemplate() {
		base.OnApplyTemplate();
		// v1.2.9 B4B-37：模板子元素统一 as + 判空（对照 AddressBar.OnApplyTemplate 的既有模式）——
		// 模板可能被替换或尚未应用完整，原实现 GetTemplateChild(...)! 强转在异常时序下会抛
		// NullReferenceException（含紧随其后的 Checked/TextChanged/Drop 等事件订阅）
		var searchToggleButton = GetTemplateChild(SearchToggleButtonKey) as ToggleButton;
		if (searchToggleButton != null) {
			searchToggleButton.Checked += SearchToggleButton_OnChecked;
			searchToggleButton.Unchecked += SearchToggleButton_OnUnchecked;
		}
		searchTextBox = GetTemplateChild(SearchTextBoxKey) as TextBox;
		if (searchTextBox != null) {
			searchTextBox.TextChanged += SearchTextBox_OnTextChanged;
		}
		var dragArea = GetTemplateChild(DragAreaKey) as ContentPresenter;
		if (dragArea != null) {
			dragArea.Drop += DragArea_OnDrop;
			dragArea.DragEnter += DragArea_OnDragEnter;
			dragArea.DragLeave += DragArea_OnDragLeave;
			dragArea.DragOver += DragArea_OnDragOver;
		}
		// 判空赋值：DragTipPanel 缺失时仅拖拽提示不可用（各使用点已做空短路）
		dragTipPanel = GetTemplateChild(DragTipPanelKey) as ContentPresenter;
	}

	private void SearchToggleButton_OnChecked(object sender, RoutedEventArgs e) {
		if (searchTextBox is not { } textBox) {
			return;  // v1.2.9 B4B-37：模板缺少搜索框部件时的防御（原实现 ! 强转，异常时序会 NRE）
		}
		textBox.Visibility = Visibility.Visible;
		textBox.Focus();
		textBox.SelectAll();
	}

	private void SearchToggleButton_OnUnchecked(object sender, RoutedEventArgs e) {
		if (searchTextBox is { } textBox) {
			textBox.Visibility = Visibility.Collapsed;
		}
	}

	private void SearchTextBox_OnTextChanged(object sender, TextChangedEventArgs e) {
		// Filter DP/Content 可能未绑定，判空避免 NRE
		if (Filter is { } filter) {
			filter.FilterString = ((TextBox)sender).Text.ToLowerInvariant();
		}
		Content?.Items.Refresh();
	}

	private void DragArea_OnDrop(object sender, DragEventArgs e) {
		// v1.2.9 B4B-36：本面板（"此电脑"）不接受文件拖放——显式拒绝并标记已处理。
		// 原实现无订阅者仍播放 DragTip 淡出动画（DragTip 从未被赋值，视觉上为空转）后静默返回、
		// 且未置 Handled；现改为明确的"不允许放置"语义
		e.Effects = DragDropEffects.None;
		e.Handled = true;
	}

	private void DragArea_OnDragEnter(object sender, DragEventArgs e) {
		if (e.Data.GetData(DataFormats.FileDrop) == null) {
			e.Effects = DragDropEffects.None;
			return;
		}
		// v1.2.9 B4B-37：空短路（模板缺少 DragTipPanel 部件时原 ! 强转会在拖拽经过时 NRE）
		dragTipPanel?.BeginAnimation(OpacityProperty, new DoubleAnimation(1d, TimeSpan.FromSeconds(0.1d)));
	}

	private void DragArea_OnDragLeave(object sender, DragEventArgs e) {
		// v1.2.9 B4B-37：空短路（同上）
		dragTipPanel?.BeginAnimation(OpacityProperty, new DoubleAnimation(0d, TimeSpan.FromSeconds(0.1d)));
	}

	private static void DragArea_OnDragOver(object sender, DragEventArgs e) {
		e.Handled = true;
		// v1.2.9 B4B-36：本面板不接受拖放（见 DragArea_OnDrop），DragOver 一律报告"不允许放置"，
		// 与 Drop 行为一致（原实现仅对非 FileDrop 数据置 None，拖文件时鼠标仍显示可放置光标）
		e.Effects = DragDropEffects.None;
		DragFilesPreview.Singleton.DragDropEffect = DragDropEffects.None;
	}
}