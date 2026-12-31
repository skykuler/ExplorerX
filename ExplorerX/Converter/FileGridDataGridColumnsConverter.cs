using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ExplorerX.Models;

namespace ExplorerX.Converter;

/// <summary>
/// 根据<see cref="DetailListType"/>选择对应的Columns
/// </summary>
internal class FileGridDataGridColumnsConverter {
	#region 详细信息 列
	public DataTemplate? Name { get; set; }
	public DataTemplate? DateModified { get; set; }
	public DataTemplate? Type { get; set; }
	public DataTemplate? FileSize { get; set; }
	public DataTemplate? CreationDate { get; set; }

	public DataTemplate? AvailableSpace { get; set; }
	public DataTemplate? TotalSpace { get; set; }
	public DataTemplate? FillRatio { get; set; }
	public DataTemplate? FileSystem { get; set; }

	public DataTemplate? FullPath { get; set; }
	#endregion

	private static void AddColumn(in GridViewColumnCollection columns, DataTemplate? template, double width, string? header = null) {
		columns.Add(new GridViewColumn {
			CellTemplate = template,
			Width = width,
			Header = header
		});
	}

	/// <summary>v1.4.7（PF-037）：上一次构建的列清单签名（列类型 / 列宽 / 名称列覆盖宽）</summary>
	private DetailListType[] lastColumnTypes = System.Array.Empty<DetailListType>();
	private double[] lastColumnWidths = System.Array.Empty<double>();
	private double? lastNameColumnWidth;

	/// <summary>
	/// v1.4.7（PF-037）：列清单未变时直接返回（不 Clear + 全量重建）。
	/// 同批 CommitChange 的多个属性通知、auto-fit、排序/分组切换会把 Convert 重复调用 2–4 次；
	/// 新建 GridView（columns.Count == 0）时缓存不命中，仍走完整构建。
	/// </summary>
	private bool IsSameColumnSignature(IList<DetailList> detailLists, double? nameColumnWidth) {
		if (lastNameColumnWidth != nameColumnWidth || detailLists.Count != lastColumnTypes.Length) {
			return false;
		}
		for (var i = 0; i < lastColumnTypes.Length; i++) {
			var (list, width) = detailLists[i];
			if (list != lastColumnTypes[i] || width != lastColumnWidths[i]) {
				return false;
			}
		}
		return true;
	}

	public void Convert(in GridViewColumnCollection columns, FileView fileView, double? nameColumnWidth = null) {
		IList<DetailList>? detailLists = fileView.DetailLists;
		detailLists ??= DetailList.GetDefaultLists(fileView.PathType);  // 如果为null，表示使用默认
		if (columns.Count > 0 && IsSameColumnSignature(detailLists, nameColumnWidth)) {
			return;  // v1.4.7（PF-037）：列清单与名称列宽均未变——复用现有列，不重建
		}
		columns.Clear();
		lastColumnTypes = new DetailListType[detailLists.Count];
		lastColumnWidths = new double[detailLists.Count];
		var columnIndex = 0;
		foreach (var (list, width) in detailLists) {
			lastColumnTypes[columnIndex] = list;
			lastColumnWidths[columnIndex] = width;
			columnIndex++;
			switch (list) {
			case DetailListType.Name:
				// 名称列宽度可被覆盖（自适应适配）：仅影响显示，不改变持久化的用户设置
				AddColumn(columns, Name, nameColumnWidth ?? width, Strings.Resources.Name);
				break;
			case DetailListType.AvailableSpace:
				AddColumn(columns, AvailableSpace, width, Strings.Resources.AvailableSpace);
				break;
			case DetailListType.TotalSpace:
				AddColumn(columns, TotalSpace, width, Strings.Resources.TotalSpace);
				break;
			case DetailListType.FileSystem:
				AddColumn(columns, FileSystem, width, Strings.Resources.FileSystem);
				break;
			case DetailListType.FillRatio:
				AddColumn(columns, FillRatio, width, Strings.Resources.FillRatio);
				break;
			case DetailListType.FullPath:
				AddColumn(columns, FullPath, width, Strings.Resources.FullPath);
				break;
			case DetailListType.DateModified:
				AddColumn(columns, DateModified, width, Strings.Resources.DateModified);
				break;
			case DetailListType.Type:
				AddColumn(columns, Type, width, Strings.Resources.Type);
				break;
			case DetailListType.FileSize:
				AddColumn(columns, FileSize, width, Strings.Resources.FileSize);
				break;
			case DetailListType.DateCreated:
				// v1.2.9：B4A-60 —— CreationDate 列模板由 XAML 赋值，未赋值（null）时原实现仍会添加列：
				// 用户启用"创建日期"列会得到有表头无内容的空白列。无模板时跳过该列并记日志（XAML 属视图簇，不在此补模板）
				if (CreationDate == null) {
					Debug.WriteLine("[FileGridDataGridColumnsConverter] CreationDate 列模板未在 XAML 配置，跳过该列");
					break;
				}
				AddColumn(columns, CreationDate, width, Strings.Resources.DateCreated);
				break;
			}
		}
		lastNameColumnWidth = nameColumnWidth;
	}
}