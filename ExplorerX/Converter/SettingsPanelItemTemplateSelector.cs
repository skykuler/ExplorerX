using System.Windows;
using System.Windows.Controls;

namespace ExplorerX.Converter;

internal class SettingsPanelItemTemplateSelector : DataTemplateSelector {
	public DataTemplate SettingsSelectItemTemplate { get; set; } = null!;

	public DataTemplate SettingsStringItemTemplate { get; set; } = null!;

	public DataTemplate SettingsBooleanItemTemplate { get; set; } = null!;

	public DataTemplate SettingsNumberItemTemplate { get; set; } = null!;

	public DataTemplate SettingsInfoItemTemplate { get; set; } = null!;

	public DataTemplate SettingsExpanderTemplate { get; set; } = null!;

	public override DataTemplate? SelectTemplate(object item, DependencyObject container) {
		return item switch {
			SettingsSelectItem => SettingsSelectItemTemplate,
			SettingsStringItem => SettingsStringItemTemplate,
			SettingsBooleanItem => SettingsBooleanItemTemplate,
			SettingsNumberItem => SettingsNumberItemTemplate,
			SettingsInfoItem => SettingsInfoItemTemplate,
			// v1.2.9：B4A-61 —— 首个选择器实例不赋值 SettingsExpanderTemplate（运行时为 null），
			// 原实现直接返回 null 模板；空引用时回退基类默认逻辑（当前分支不可达，模型一扩展即暴露）
			_ => SettingsExpanderTemplate ?? base.SelectTemplate(item, container)
		};
	}
}