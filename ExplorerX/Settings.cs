using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using ExplorerX.Assets;
using ExplorerX.Command;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Services;
using ExplorerX.Utils;
using ExplorerX.Views.Controls;
using Microsoft.Win32;

namespace ExplorerX;

internal class SettingsCategory {
	public SettingsCategory(string header) {
		Header = header;
	}

	public string Header { get; }

	public List<SettingsCategoryItem> Items { get; } = new();
}

internal abstract class SettingsCategoryItem {
	protected SettingsCategoryItem(string header, string? description, string? icon) {
		Header = header;
		Description = description;
		if (icon != null) {
			Icon = Application.Current.Resources[icon] as ImageSource;
			// v1.2.9：未命中资源时补诊断——Settings.xml 的 icon="..." 是资源名的字符串引用面
			// （经此处的字符串索引使用），删除资源时会漏掉这条路径（表现为设置界面图标静默消失）；
			// 记日志便于再次漏删时可见（不改变行为，Icon 照旧为 null）
			if (Icon == null) {
				App.Log("[Settings] 设置图标资源未命中：" + icon);
			}
		}
	}

	public string Header { get; }

	public string? Description { get; }

	public ImageSource? Icon { get; }
}

internal class SettingsExpander : SettingsCategoryItem {
	public SettingsExpander(string header, string? description, string? icon) : base(header, description, icon) { }

	public List<SettingsItem> Items { get; } = new();
}

/// <summary>
/// 纯展示的信息项（用于"关于"页面），不参与设置的读写，也没有对应的注册表值。
/// 可通过 <c>text</c> 属性指定展示文本（支持 {Version} 占位符），
/// 通过 <c>url</c> 属性指定可打开的链接（存在时显示"打开"按钮）。
/// </summary>
internal class SettingsInfoItem : SettingsCategoryItem {
	public SettingsInfoItem(string header, string? text, string? url) : base(header, null, null) {
		Text = text;
		Url = url;
		if (!string.IsNullOrEmpty(url)) {
			OpenUrlCommand = new SimpleCommand(() => {
				try {
					Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
				} catch {
					// 打开链接失败（无默认浏览器等）静默忽略，不影响设置面板
				}
			});
		}
	}

	public string? Text { get; }

	public string? Url { get; }

	public ICommand? OpenUrlCommand { get; }
}

internal enum SettingsType {
	Unknown,
	Boolean,
	Number,
	String,
	Select,
	Info,
}

internal abstract class SettingsItem : SettingsCategoryItem, INotifyPropertyChanged {
	private class EmptySettingsItem : SettingsItem {
		public EmptySettingsItem() : base(null!, null!, null, null, SettingsType.Unknown) { }
	}

	internal static SettingsItem Empty { get; } = new EmptySettingsItem();

	protected readonly IConfigureService configure;

	protected SettingsItem(string fullName, string header, string? description, string? icon, SettingsType type) : base(header, description, icon) {
		FullName = fullName;
		Type = type;
		Self = this;

		configure = Service.Resolve<IConfigureService>();
	}

	public string FullName { get; }

	public SettingsType Type { get; }

	public object? Value {
		get => value;
		set {
			// v1.2.9：改值比较（B4B-42）——原 `this.value != value` 对 object 是引用比较，
			// 同值重设（如绑定回写 int/double 装箱新实例）也会触发保存/Changed 通知（重复解码大图等）
			if (!object.Equals(this.value, value)) {
				this.value = value;
				OnPropertyChanged();
				OnPropertyChanged(nameof(Self));
				// v1.2.9：Empty 项写路径短路（B4B-46）——SettingsItem.Empty 的 FullName 为 null，
				// 未注册键上写值/删除会抛 ArgumentNullException（当前不可达但属埋雷）
				if (FullName != null) {
					if (value != null) {
						configure.SaveToBuffer(FullName, value);
					} else {
						configure.Delete(FullName);
					}
				}
				InvokeChangedSafely();
			}
		}
	}

	private object? value;

	/// <summary>
	/// 逐个调用 Changed 订阅者并隔离异常。
	/// 直接用 `Changed?.Invoke(this)` 时，任一订阅者抛异常都会中断后续订阅者，
	/// 而且本方法的调用栈位于 WPF 绑定写回路径上——异常冒泡即未捕获异常（崩溃）
	/// </summary>
	private void InvokeChangedSafely() {
		var handlers = Changed;
		if (handlers == null) {
			return;
		}
		foreach (var handler in handlers.GetInvocationList()) {
			try {
				((Action<SettingsItem>)handler).Invoke(this);
			} catch (Exception e) {
				App.Log("[Settings] 处理设置变更失败 " + FullName + ": " + e.Message);
			}
		}
	}

	/// <summary>
	/// 用于Binding
	/// </summary>
	public SettingsItem Self { get; }

	/// <summary>
	/// 设置默认值。只改内存不写注册表——否则用户从未修改过的项也会在首次启动时落盘，
	/// 使"新键为空"这一判据被默认值污染（MigrateFromOldKey 依赖它判断是否需要迁移旧版设置）。
	/// v1.2.9（B4B-41）：增加 xmlDefault 参数——存储值缺失/无效时数值项需要回退到 XML default
	/// （而非 Max），该值只在调用点可得，故显式传入；基类语义等价于原先的 `value ?? default` 合并
	/// </summary>
	public virtual void SetDefaultValue(object? value, string? xmlDefault = null) {
		SetValueInternal(value ?? xmlDefault);
	}

	/// <summary>
	/// 直接设置Value（不写注册表、不触发Changed事件）
	/// </summary>
	/// <param name="value"></param>
	internal virtual void SetValueInternal(object? value) {
		this.value = value;
		OnPropertyChanged(nameof(Value));
		OnPropertyChanged(nameof(Self));
	}

	public bool AsBoolean(bool defaultValue = default) {
		// v1.2.9：先判 null（B4B-43）——Convert.ToBoolean(null)=false 不抛异常，
		// 原实现下 defaultValue 参数对 null 从不生效
		if (Value is null) {
			return defaultValue;
		}
		try {
			return Convert.ToBoolean(Value);
		} catch {
			return defaultValue;
		}
	}

	public int AsInt32(int defaultValue = default) {
		// v1.2.9：先判 null（B4B-43）——Convert.ToInt32(null)=0 不抛异常，defaultValue 对 null 不生效
		if (Value is null) {
			return defaultValue;
		}
		try {
			return Convert.ToInt32(Value);
		} catch {
			return defaultValue;
		}
	}

	public double AsDouble(double defaultValue = default) {
		// v1.2.9：先判 null（B4B-43）——Convert.ToDouble(null)=0 不抛异常，defaultValue 对 null 不生效
		if (Value is null) {
			return defaultValue;
		}
		try {
			return Convert.ToDouble(Value);
		} catch {
			return defaultValue;
		}
	}

	public string AsString(string defaultValue = "") => Value?.ToString() ?? defaultValue;

	/// <summary>
	/// 与<see cref="PropertyChanged"/>不同，这个是专门用于监测值的变化
	/// </summary>
	public event Action<SettingsItem>? Changed;

	public event PropertyChangedEventHandler? PropertyChanged;

	protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) {
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}
}

internal class SettingsSelectItem : SettingsItem {
	public class Item {
		public Item(string header, int value) {
			Header = header.L();
			Value = value;
		}

		public string Header { get; }

		public int Value { get; }

		public override string ToString() {
			return Header;
		}
	}

	public List<Item> Items { get; } = new();

	public int SelectedIndex {
		get {
			var value = AsInt32();
			return Items.FindIndex(i => i.Value == value);
		}
		set {
			if (value < 0) {
				// v1.4.7（F-030）：绑定层瞬时写 -1（选项切换/Items 重建期间的瞬态）直接忽略——
				// 原实现写 Value=null → configure.Delete(FullName) 会把注册表值删掉、丢失用户设置
				return;
			}
			if (value >= Items.Count) {
				Value = null;
			} else {
				Value = Items[value].Value;
			}
		}
	}

	public SettingsSelectItem(string fullName, string header, string? description, string? icon) : base(fullName, header, description, icon, SettingsType.Select) {
		Changed += _ => OnPropertyChanged(nameof(SelectedIndex));
	}

	public override void SetDefaultValue(object? value, string? xmlDefault = null) {
		// 与基类相同的合并语义（存储值优先，其次 XML default）
		value ??= xmlDefault;
		if (value is int i) {
			SetValueInternal(i);
		} else {
			SetValueInternal(0);
		}
	}

	/// <summary>
	/// 选项全部解析完成后校准选中值（B4B-47）：当前值不对应任何选项时（如 option 编号不从 0 开始、
	/// 存储值来自旧版本已被裁剪的选项），回退到第一个选项值。
	/// 原实现只在 option 解析处做 `Value ??= Items[0].Value`——SetDefaultValue 已保证非 null，
	/// 该兜底不可达；且其"回退到第一个选项"的意图对"值非 null 但不匹配任何选项"的
	/// 场景（SelectedIndex=-1、界面无选中项）无效。现由 LoadSettings 在解析结束后统一调用本方法
	/// </summary>
	public void EnsureValidSelection() {
		if (Items.Count == 0) {
			return;
		}
		var current = AsInt32();
		if (Items.FindIndex(i => i.Value == current) < 0) {
			SetValueInternal(Items[0].Value);
		}
	}

	/// <summary>
	/// SelectedIndex依赖Value，但基类只通知Value/Self，绑定Self.SelectedIndex不会刷新
	/// </summary>
	internal override void SetValueInternal(object? value) {
		base.SetValueInternal(value);
		OnPropertyChanged(nameof(SelectedIndex));
	}
}

internal class SettingsBooleanItem : SettingsItem {
	public SettingsBooleanItem(string fullName, string header, string? description, string? icon) : base(fullName, header, description, icon, SettingsType.Boolean) { }
}

internal class SettingsNumberItem : SettingsItem {
	public double Min { get; }

	public double Max { get; }

	public SettingsNumberItem(string fullName, string header, double min, double max, string? description, string? icon) : base(fullName, header, description, icon, SettingsType.Number) {
		Min = min;
		Max = max;
	}

	public override void SetDefaultValue(object? value, string? xmlDefault = null) {
		// v1.2.9（B4B-41）：
		// ① 解析改用 InvariantCulture——原 double.TryParse 依赖 CurrentCulture，de/fr 等区域
		//    "0.8" 会被解析成 8（"." 是千位分隔符），越界后默认值失真；
		// ② 回退顺序：有效存储值 → XML default → Max。原实现在解析失败/越界时直接回退 Max，
		//    存储值损坏（旧版本遗留、超出新范围）时默认值失真为上限
		if (TryParseNumber(value, out var number) && number <= Max && number >= Min) {
			SetValueInternal(number);
			return;
		}
		if (TryParseNumber(xmlDefault, out number) && number <= Max && number >= Min) {
			SetValueInternal(number);
			return;
		}
		SetValueInternal(Max);
	}

	private static bool TryParseNumber(object? value, out double number) {
		number = 0d;
		if (value == null) {
			return false;
		}
		var raw = value.ToString();
		// v1.2.9 收尾：与 RegistryConfigure.LoadDouble 完全同构的双格式兜底——
		// 先 InvariantCulture（v1.2.9 起的新写入格式），失败再 CurrentCulture（兼容本修复前
		// 按区域格式写入的旧值，如 de-DE 的 "0,8"；也覆盖 boxed double 经 CurrentCulture
		// ToString 传参的场景）；全失败才由调用方回退 XML default / Max
		if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) {
			return true;
		}
		return double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out number);
	}
}

internal class SettingsStringItem : SettingsItem {
	public SimpleCommand? BrowserFileCommand { get; set; }

	public SettingsStringItem(string fullName, string header, string? description, string? icon) : base(fullName, header, description, icon, SettingsType.String) { }

	public void SetBrowserFileCommand(string filter) {
		BrowserFileCommand = new SimpleCommand(() => {
			var ofd = new OpenFileDialog {
				CheckFileExists = true,
				Filter = filter
			};
			if (ofd.ShowDialog().GetValueOrDefault()) {
				Value = ofd.FileName;
			}
		});
	}
}

public enum ColorMode {
	FollowSystem,
	Light,
	Dark
}

public enum WindowBackdrop {
	SolidColor,
	Acrylic,
	Mica
}

internal sealed class Settings : INotifyPropertyChanged {
	public static Settings Current { get; } = new();

	public ObservableCollection<SettingsCategory> Categories { get; } = new();

	private readonly Dictionary<string, SettingsItem> settings = new();
	private readonly IConfigureService configure;

	#region 特殊/常用设置

	public static class CommonSettings {
		public const string ColorMode = "Appearance.ColorMode";
		public const string AccentColor = "Appearance.AccentColor";
		public const string AutoFitNameColumn = "Appearance.AutoFitNameColumn";
		public const string WindowBackdrop = "Appearance.Background.WindowBackdrop";
		public const string BackgroundImage = "Appearance.Background.BackgroundImage";
		public const string BackgroundImageOpacity = "Appearance.Background.BackgroundImageOpacity";

		public const string DoubleClickGoUpperLevel = "Common.DoubleClickGoUpperLevel";

		public const string WhenCloseTheLastTab = "Customize.WhenCloseTheLastTab";
		public const string AutoSleepPinnedTabs = "Customize.AutoSleepPinnedTabs";
		public const string SleepAfterMinutes = "Customize.SleepAfterMinutes";
		public const string ContextMenuStyle = "Customize.ContextMenuStyle";
		public const string DontAskWhenClosingMultiTabs = "Customize.DontAskWhenClosingMultiTabs";
		public const string DontAskWhenChangeExtension = "Customize.DontAskWhenChangeExtension";
		public const string DontAskWhenRecycle = "Customize.DontAskWhenRecycle";
		public const string DontAskWhenDelete = "Customize.DontAskWhenDelete";

		public const string ShowHiddenFilesAndFolders = "Advanced.ShowHiddenFilesAndFolders";
		public const string ShowProtectedSystemFilesAndFolders = "Advanced.ShowProtectedSystemFilesAndFolders";

		/// <summary>
		/// v1.2.21（L1）：需要"变更后立即刷新已打开目录"的设置键。
		/// 这些项影响目录枚举结果（哪些文件/文件夹可见）——原实现仅在"下次枚举"时被读取，
		/// 用户改完设置后当前目录无任何变化（需手动刷新或重进），构成功能逻辑排斥。
		/// 其余设置项（外观类/交互类）变更后无需刷新列表，故不在此列。
		/// </summary>
		public static readonly string[] RefreshRequiredKeys = {
			ShowHiddenFilesAndFolders,
			ShowProtectedSystemFilesAndFolders
		};
	}

	/// <summary>
	/// 曾被固定的标签页路径的配置键（保存在注册表配置中，用于跨会话记住固定状态）
	/// </summary>
	private const string PinnedTabPathsKey = "PinnedTabPaths";

	/// <summary>
	/// 读取"已固定标签页"的路径集合（跨会话记忆；文件名不含 '|'，可安全用作分隔符）
	/// </summary>
	public static string[] LoadPinnedTabPaths() {
		try {
			var raw = Current.configure.LoadString(PinnedTabPathsKey);
			return string.IsNullOrEmpty(raw)
				? Array.Empty<string>()
				: raw.Split('|', StringSplitOptions.RemoveEmptyEntries);
		} catch {
			return Array.Empty<string>();
		}
	}

	/// <summary>
	/// 保存"已固定标签页"的路径集合
	/// </summary>
	public static void SavePinnedTabPaths(IEnumerable<string> paths) {
		try {
			Current.configure.Save(PinnedTabPathsKey, string.Join("|", paths));
		} catch {
			// 保存失败不影响本次会话内的固定状态
		}
	}

	public static CultureInfo CurrentCulture { get; private set; } = new("zh-CN");  // 精简：只保留中文

	public static event Action? ThemeChanged;

	/// <summary>
	/// 逐个调用主题变更订阅者并隔离异常。
	/// 主题切换由设置项变更（CheckBox/下拉框绑定写回）触发，正处于 WPF 绑定写回路径上——
	/// 任一订阅者抛异常都会中断其它订阅者（如窗口已换肤、托盘图标没换），
	/// 异常冒泡更会变成未捕获异常直接崩溃
	/// </summary>
	private static void RaiseThemeChangedSafely() {
		var handlers = ThemeChanged;
		if (handlers == null) {
			return;
		}
		foreach (var handler in handlers.GetInvocationList()) {
			try {
				((Action)handler).Invoke();
			} catch (Exception e) {
				App.Log("[Settings] 主题变更处理失败: " + e.Message);
			}
		}
	}

	public Settings() {
		configure = Service.Resolve<IConfigureService>();
	}

	/// <summary>
	/// 是否为暗色模式，根据设置获取，如果是跟随系统，就获取系统色
	/// </summary>
	public bool IsDarkMode {
		get {
			var colorMode = (ColorMode)settings[CommonSettings.ColorMode].AsInt32();
			switch (colorMode) {
			case ColorMode.FollowSystem:
				try {
					using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
					return key?.GetValue("AppsUseLightTheme") is 0;
				} catch {
					return false;
				}
			case ColorMode.Light:
				return false;
			case ColorMode.Dark:
				return true;
			default:
				return false;
			}
		}
	}

	public WindowBackdrop WindowBackdrop => (WindowBackdrop)settings[CommonSettings.WindowBackdrop].AsInt32();

	/// <summary>
	/// 用户选择的主色调（强调色）；返回 null 表示跟随系统（使用系统玻璃色）。
	/// 选项索引与 Assets/Config/Settings.xml 中 AccentColor 的 option 顺序一一对应。
	/// </summary>
	public Color? SelectedAccentColor {
		get {
			// 配色色板（索引 0 为"跟随系统"）
			// 注：蓝色取自用户截图中确认的取值 #006FC7（Windows 11 常见强调色系）
			return settings[CommonSettings.AccentColor].AsInt32() switch {
				1 => Color.FromRgb(0x00, 0x6F, 0xC7),  // 蓝色
				2 => Color.FromRgb(0x00, 0xB7, 0xC3),  // 青色
				3 => Color.FromRgb(0x10, 0x7C, 0x10),  // 绿色
				4 => Color.FromRgb(0xB8, 0x86, 0x00),  // 黄色（暗色下更清晰）
				5 => Color.FromRgb(0xCA, 0x50, 0x10),  // 橙色
				6 => Color.FromRgb(0xC4, 0x2B, 0x1C),  // 红色
				7 => Color.FromRgb(0x87, 0x64, 0xB8),  // 紫色
				8 => Color.FromRgb(0xC2, 0x39, 0xB3),  // 粉色
				_ => null                               // 0 或未设置：跟随系统
			};
		}
	}

	/// <summary>
	/// 实际用于主题的主色：优先用户选择的配色，未选择时用系统玻璃色（强调色）
	/// </summary>
	// v1.2.10（V129-04）：强转改为类型判断 + 兜底色——高对比度/特殊主题下 WindowGlassBrush
	// 可能不是 SolidColorBrush，强转会抛 InvalidCastException；本属性位于启动主题应用路径，
	// 异常即启动失败。兜底取 Windows 默认强调蓝
	public Color AccentColorOrDefault => SelectedAccentColor
		?? (SystemParameters.WindowGlassBrush as SolidColorBrush)?.Color
		?? Color.FromRgb(0x00, 0x78, 0xD4);

	public ImageSource? BackgroundImage { get; set; }

	public double BackgroundImageOpacity => this[CommonSettings.BackgroundImageOpacity].AsDouble();

	/// <summary>v1.4.7（PF-026）：背景图加载代次号——快速更换背景图时丢弃过期的解码结果</summary>
	private int backgroundImageGeneration;

	private async void BackgroundImage_OnChanged(SettingsItem si) {
		var generation = ++backgroundImageGeneration;
		var path = si.AsString().Trim(' ').Trim('"').Trim(' ');
		if (!File.Exists(path)) {
			BackgroundImage = null;
			OnPropertyChanged(nameof(BackgroundImage));
			return;
		}
		try {
			// v1.4.7（PF-026）：解码放后台线程（产物 Freeze 后可跨线程赋值），避免启动/更换背景图时卡 UI；
			// OnLoad 立即解码：默认延迟解码会持有文件锁（背景图无法删除/修改）
			var image = await Task.Run(() => {
				try {
					var bitmap = new BitmapImage();
					bitmap.BeginInit();
					bitmap.CacheOption = BitmapCacheOption.OnLoad;
					bitmap.UriSource = new Uri(path);
					bitmap.EndInit();
					bitmap.Freeze();
					return bitmap;
				} catch (Exception ex) {
					// v1.3.5（P2 修复）：用户选了背景图却毫无反应（损坏/超大/格式不支持），
					// 原先完全无痕；补一条日志便于排查
					App.Log("[Settings] 背景图加载失败，已回退无背景: " + path + " | " + ex.Message);
					return null;
				}
			});
			if (generation != backgroundImageGeneration) {
				return;  // 已被更新的背景图设置取代
			}
			BackgroundImage = image;
			OnPropertyChanged(nameof(BackgroundImage));
		} catch (Exception ex) {
			if (generation != backgroundImageGeneration) {
				return;
			}
			App.Log("[Settings] 背景图加载失败，已回退无背景: " + path + " | " + ex.Message);
			BackgroundImage = null;
			OnPropertyChanged(nameof(BackgroundImage));
		}
	}

	/// <summary>
	/// 展开信息项文本中的占位符：{Version} 替换为程序集版本号（如 0.7.26）
	/// </summary>
	private static string? ExpandInfoText(string? text) {
		if (string.IsNullOrEmpty(text)) {
			return text;
		}
		var version = Assembly.GetExecutingAssembly().GetName().Version;
		return text.Replace("{Version}", version != null ? version.ToString(3) : "?");
	}

	private void RegisterEvents() {		// 不能清空 ThemeChanged：窗口已订阅时（LoadSettings 二次调用）会导致主题联动永久失效

		settings[CommonSettings.WindowBackdrop].Changed += static _ => RaiseThemeChangedSafely();

		settings[CommonSettings.BackgroundImage].Changed += BackgroundImage_OnChanged;
		BackgroundImage_OnChanged(settings[CommonSettings.BackgroundImage]);

		settings[CommonSettings.BackgroundImageOpacity].Changed += _ => OnPropertyChanged(nameof(BackgroundImageOpacity));
		settings[CommonSettings.ColorMode].Changed += static _ => RaiseThemeChangedSafely();  // 更改颜色
		// 切换配色（强调色）：立即重绘主题
		settings[CommonSettings.AccentColor].Changed += static _ => RaiseThemeChangedSafely();
	}

	#endregion

	public SettingsItem this[string name] {
		get {
			if (settings.TryGetValue(name, out var value)) {
				return value;
			}
			return SettingsItem.Empty;
		}
	}

	public void LoadSettings() {
		// 幂等：重复调用不应再次解析 XML 并往 Categories 追加一遍（会产生重复的设置页）
		if (Categories.Count > 0) {
			return;
		}
		using var stream = new MemoryStream(Embedded.Config_Settings);
		using var xml = XmlReader.Create(stream);
		if (!xml.Read() || xml.Name != "settings") {
			return;
		}

		SettingsCategory? category = null;
		SettingsExpander? expander = null;
		SettingsItem? item = null;
		while (xml.Read()) {
			string? header;
			switch (xml.Name) {
			case "category":
				if (xml.NodeType == XmlNodeType.EndElement && category != null) {
					Categories.Add(category);
					category = null;
				} else if ((header = xml.GetAttribute("header")) != null) {
					category = new SettingsCategory(header);
				}
				break;
			case "expander":
				if (xml.NodeType == XmlNodeType.EndElement) {
					expander = null;
				} else if (category != null && (header = xml.GetAttribute("header")) != null) {
					expander = new SettingsExpander(header, xml.GetAttribute("description"), xml.GetAttribute("icon"));
					category.Items.Add(expander);
				}
				break;
			case "item":
				if (xml.NodeType == XmlNodeType.EndElement) {
					item = null;
				} else if (category != null && (header = xml.GetAttribute("header")) != null) {
					if (!Enum.TryParse<SettingsType>(xml.GetAttribute("type"), true, out var type)) {
						continue;
					}
					if (type == SettingsType.Info) {
						// 纯展示项（"关于"页面）：直接挂到分类下，不进入设置字典
						if (expander == null) {
							category.Items.Add(new SettingsInfoItem(header, ExpandInfoText(xml.GetAttribute("text")), xml.GetAttribute("url")));
						}
						continue;
					}
					string fullName;
					if (expander != null) {
						fullName = category.Header + '.' + expander.Header + '.' + header;
					} else {
						fullName = category.Header + '.' + header;
					}
					switch (type) {
					case SettingsType.Boolean:
						item = new SettingsBooleanItem(fullName, header, xml.GetAttribute("description"), xml.GetAttribute("icon"));
						break;
					case SettingsType.Number:
						// v1.2.9 收尾（V129-04）：min/max 同 B4B-41 一律按 InvariantCulture 解析——
						// XML 是程序自带文件、数值恒为 "0.8" 式 invariant 写法，原 CurrentCulture 解析
						// 在 de/fr 区域会失败或失真（"0.8" → 8）
						if (!double.TryParse(xml.GetAttribute("min"), NumberStyles.Float, CultureInfo.InvariantCulture, out var min)) {
							min = 0;
						}
						if (!double.TryParse(xml.GetAttribute("max"), NumberStyles.Float, CultureInfo.InvariantCulture, out var max)) {
							max = 0;
						}
						item = new SettingsNumberItem(fullName, header, min, max, xml.GetAttribute("description"), xml.GetAttribute("icon"));
						break;
					case SettingsType.String:
						item = new SettingsStringItem(fullName, header, xml.GetAttribute("description"), xml.GetAttribute("icon"));
						break;
					case SettingsType.Select:
						item = new SettingsSelectItem(fullName, header, xml.GetAttribute("description"), xml.GetAttribute("icon"));
						break;
					default:
						continue;
					}
					// v1.2.9（B4B-41）：存储值与 XML default 分开传入——数值项解析失败/越界时需要
					// 回退到 XML default（而非 Max），该值只在解析点可得
					item.SetDefaultValue(configure.Load(fullName), xml.GetAttribute("default"));
					if (expander != null) {
						expander.Items.Add(item);
					} else {
						category.Items.Add(item);
					}
					settings.Add(fullName, item);
				}
				break;
			case "option": {
				if (xml.NodeType == XmlNodeType.Element && item is SettingsSelectItem ssi && (header = xml.GetAttribute("header")) != null) {
					if (!int.TryParse(xml.GetAttribute("value"), out var value)) {
						value = ssi.Items.Count;
					}
					ssi.Items.Add(new SettingsSelectItem.Item(header, value));
					// v1.2.9（B4B-47）：原 `ssi.Value ??= ssi.Items[0].Value` 为不可达兜底
					// （SetDefaultValue 已保证非 null）。"回退到第一个选项"的语义移至解析结束后统一校准
					// （见 LoadSettings 末尾 EnsureValidSelection）
				}
				break;
			}
			case "browse": {
				if (xml.NodeType == XmlNodeType.Element && item is SettingsStringItem ssi) {
					ssi.SetBrowserFileCommand(xml.GetAttribute("filter") ?? "*.*|*.*");
				}
				break;
			}
			}
		}

		// v1.2.9（B4B-47）：全部 option 解析完毕后校准 Select 项的选中值——
		// 值非 null 但不对应任何选项（option 编号不从 0 开始、存储值来自旧版本）时
		// SelectedIndex 会是 -1（界面无选中项），此处统一回退到第一个选项
		foreach (var settingsItem in settings.Values) {
			if (settingsItem is SettingsSelectItem selectItem) {
				selectItem.EnsureValidSelection();
			}
		}

		// 设置窗口背景材质（仅内存默认值，不落盘：用户未改过就不该写注册表）
		if (configure.Load(CommonSettings.WindowBackdrop) == null) {
			if (Environment.OSVersion.Version >= Version.Parse("10.0.22000.0")) {
				this[CommonSettings.WindowBackdrop].SetValueInternal(2);  // Mica
			} else {
				this[CommonSettings.WindowBackdrop].SetValueInternal(1);  // Acrylic
			}
		}

		RegisterEvents();
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	private void OnPropertyChanged([CallerMemberName] string? propertyName = null) {
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}
}