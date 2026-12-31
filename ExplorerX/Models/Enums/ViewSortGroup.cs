namespace ExplorerX.Models.Enums;

/// <summary>
/// 用于使用弹出式菜单切换View SortBy GroupBy 的CommandParameter
/// </summary>
public enum ViewSortGroup : short {
	// View
	GiantIcons,
	LargeIcons,
	MediumIcons,
	SmallIcons,
	List,
	Details,
	Tiles,
	Content,
	
	// Sort
	SortByName = 128,
	SortByDateModified,
	SortByType,
	SortByFileSize,
	SortByDateCreated,  // v1.2.19（M2）：追加于末尾（勿在中间插入——保持既有成员值稳定）

	Ascending = 256,
	Descending,

	// GroupBy
	GroupByNone,
	GroupByName,
	GroupByDateModified,
	GroupByType,
	GroupByFileSize,
}