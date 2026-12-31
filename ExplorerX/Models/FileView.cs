using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using ExplorerX.Annotations;
using ExplorerX.Models.Enums;
using ExplorerX.Utils;

namespace ExplorerX.Models;

/// <summary>
/// 文件视图类型
/// </summary>
public enum FileViewType {
	/// <summary>
	/// 图标，表现为WarpPanel，每个小格上边是缩略图下边是文件名
	/// </summary>
	Icons,
	/// <summary>
	/// 列表，表现为WarpPanel，每个小格左边是缩略图右边是文件名
	/// </summary>
	List,
	/// <summary>
	/// 详细信息，表现为DataGrid，上面有Header，一列一列的
	/// </summary>
	Details,
	/// <summary>
	/// 平铺，表现为WarpPanel，每个小格左边是缩略图右边从上到下依次是文件名、文件类型描述、文件大小
	/// </summary>
	Tiles,
	/// <summary>
	/// 内容，表现为DataGrid，但Header不可见，左边是图标、文件名、大小，右边是详细信息
	/// </summary>
	Content
}

/// <summary>
/// 选择详细信息中的显示列
/// </summary>
/// <remarks>
/// v1.2.8 兼容性约束：本枚举的整数值会写入 DB（FileViewSqliteContext 的 SortBy 列、
/// DetailList.Encode 的 DetailListsData 首字节），跨版本复用无迁移。
/// 原成员 OriginalLocation(5)/DateDeleted(6)（回收站专用列）已移除，**序号 5/6 空置保留、勿复用**；
/// 其后存活成员全部显式赋旧序号，保证升级用户的旧配置读回后语义不变。
/// 后续新增成员一律追加在末尾并显式赋值，禁止在中间插入（会移位后续值，错译旧 DB）。
/// </remarks>
public enum DetailListType : byte {
	/// <summary>
	/// 名称
	/// </summary>
	Name,

	#region 主页

	/// <summary>
	/// 可用空间
	/// </summary>
	AvailableSpace,
	/// <summary>
	/// 总大小
	/// </summary>
	TotalSpace,
	/// <summary>
	/// 文件系统（NTFS、FAT）
	/// </summary>
	FileSystem,
	/// <summary>
	/// 填充的百分比
	/// </summary>
	FillRatio,

	#endregion

	// 序号 5（原 OriginalLocation）、6（原 DateDeleted）空置：已删回收站列保留的 DB 兼容序号，勿复用

	#region 搜索

	/// <summary>
	/// 所在文件夹
	/// </summary>
	FullPath = 7,

	#endregion

	/// <summary>
	/// 修改日期
	/// </summary>
	DateModified = 8,
	/// <summary>
	/// 类型
	/// </summary>
	Type = 9,
	/// <summary>
	/// 文件大小
	/// </summary>
	FileSize = 10,
	/// <summary>
	/// 创建日期
	/// </summary>
	DateCreated = 11
}

/// <summary>
/// 详细信息中的一列，包括列的类型和宽度
/// </summary>
public class DetailList : IByteCodec {
	public DetailListType ListType { get; set; }

	/// <summary>
	/// 列宽，小于0表示自动宽度
	/// </summary>
	public double Width { get; set; }

	private static readonly DetailList[] DefaultHomeDetailLists = {
		new(DetailListType.Name, 300),
		new(DetailListType.Type, 100),
		new(DetailListType.AvailableSpace, 100),
		new(DetailListType.TotalSpace, 100),
		new(DetailListType.FillRatio, 150),
		new(DetailListType.FileSystem, 100)
	};

	private static readonly DetailList[] DefaultLocalFolderDetailLists = {
		new(DetailListType.Name, 300),
		new(DetailListType.DateModified, 200),
		new(DetailListType.Type, 100),
		new(DetailListType.FileSize, 100)
	};

	private static readonly DetailList[] DefaultSearchDetailLists = {
		new(DetailListType.Name, 300),
		new(DetailListType.DateModified, 200),
		new(DetailListType.Type, 100),
		new(DetailListType.FileSize, 100),
		new(DetailListType.FullPath, 800)
	};

	public static DetailList[] GetDefaultLists(PathType pathType) {
		return pathType switch {
			PathType.Home => DefaultHomeDetailLists,
			PathType.LocalFolder => DefaultLocalFolderDetailLists,
			PathType.Search => DefaultSearchDetailLists,
			_ => DefaultLocalFolderDetailLists
		};
	}

	public DetailList() { }

	public DetailList(DetailListType listType, double width) {
		ListType = listType;
		Width = width;
	}

	/// <summary>
	/// 供 foreach 解构使用（FileGridDataGridColumnsConverter 等处：foreach (var (list, width) in detailLists)）
	/// </summary>
	internal void Deconstruct(out DetailListType listType, out double width) {
		listType = ListType;
		width = Width;
	}

	public int Length => sizeof(DetailListType) + sizeof(double);

	public void Encode(Span<byte> buf) {
		// v1.2.9：B4A-52 —— 入口长度校验：Encode/Decode 是公共接口成员，外部短缓冲原先在 buf[0]/Slice(1) 处
		// 直接越界（异常信息不可读）；改为显式参数异常
		if (buf.Length < Length) {
			throw new ArgumentException($"缓冲区不足：需要 {Length} 字节，实际 {buf.Length}", nameof(buf));
		}
		buf[0] = (byte)ListType;
		// 写全 8 字节 double（原实现只写 2 字节，Decode 时 BitConverter.ToDouble 因 span 不足抛异常）
		BinaryPrimitives.WriteDoubleLittleEndian(buf.Slice(1), Width);
	}

	public void Decode(ReadOnlySpan<byte> buf) {
		if (buf.Length < Length) {
			throw new ArgumentException($"缓冲区不足：需要 {Length} 字节，实际 {buf.Length}", nameof(buf));
		}
		ListType = (DetailListType)buf[0];
		Width = BinaryPrimitives.ReadDoubleLittleEndian(buf.Slice(1));
	}
}

/// <summary>
/// 当前路径的类型
/// </summary>
/// <remarks>
/// v1.2.8 兼容性约束：本枚举的整数值会写入 DB（FileViewSqliteContext 的 PathType 列），跨版本复用无迁移。
/// 原成员 RecycleBin(4) 已移除，**序号 4 空置保留、勿复用**；其后存活成员全部显式赋旧序号，
/// 保证升级用户的旧配置读回后语义不变。后续新增成员一律追加在末尾并显式赋值，禁止在中间插入。
/// </remarks>
public enum PathType {
	Unknown,
	/// <summary>
	/// 首页，“此电脑”
	/// </summary>
	Home,
	/// <summary>
	/// 本地文件夹
	/// </summary>
	LocalFolder,
	/// <summary>
	/// 本地文件，仅在传参时使用
	/// </summary>
	LocalFile,

	// 序号 4（原 RecycleBin）空置：已删回收站路径类型保留的 DB 兼容序号，勿复用

	/// <summary>
	/// 搜索文件的结果
	/// </summary>
	Search = 5,
	/// <summary>
	/// 网络驱动器
	/// </summary>
	NetworkDisk = 6,
	OneDrive = 7,
	/// <summary>
	/// 在一个压缩文件里
	/// </summary>
	Zip = 8,
	Other = 9
}

/// <summary>
/// 记录一个文件夹的视图状态，即排序方式、分组依据和查看类型，还包括详细信息的列的项目大小
/// </summary>
[Serializable]
public class FileView : INotifyPropertyChanged {
	/// <summary>
	/// "全局默认"视图记录的伪路径键（v1.2.20 C4「应用到所有文件夹」）。
	/// Windows 路径不允许 '*' 字符，保证与任何真实文件夹路径不冲突；
	/// 加载时若本目录无独立记录，回退查询该键的记录作为默认视图。
	/// </summary>
	public const string GlobalDefaultPath = "*";

	private readonly HashSet<string> changedPropertiesName = new();

	public string? FullPath {
		get => fullPath;
		set {
			if (fullPath != value) {
				fullPath = value;
				StageChange();
			}
		}
	}
	private string? fullPath;

	public PathType PathType {
		get => pathType;
		set {
			if (pathType != value) {
				pathType = value;
				StageChange();
			}
		}
	}
	private PathType pathType;

	public DetailListType SortBy {
		get => sortBy;
		set {
			if (sortBy != value) {
				sortBy = value;
				StageChange();
				UpdateUI(nameof(SortByIndex));
			}
		}
	}
	private DetailListType sortBy;

	public ViewSortGroup SortByIndex => SortBy switch {
		DetailListType.Name => ViewSortGroup.SortByName,
		DetailListType.DateModified => ViewSortGroup.SortByDateModified,
		DetailListType.Type => ViewSortGroup.SortByType,
		DetailListType.FileSize => ViewSortGroup.SortByFileSize,
		DetailListType.DateCreated => ViewSortGroup.SortByDateCreated,  // v1.2.19（M2）
		_ => 0
	};

	public bool IsAscending {
		get => isAscending;
		set {
			if (isAscending != value) {
				isAscending = value;
				StageChange();
				UpdateUI();
			}
		}
	}
	private bool isAscending;

	public DetailListType? GroupBy {
		get => groupBy;
		set {
			if (groupBy != value) {
				groupBy = value;
				UpdateUI();
				UpdateUI(nameof(GroupByIndex));
			}
		}
	}
	private DetailListType? groupBy;

	public ViewSortGroup GroupByIndex => GroupBy switch {
		DetailListType.Name => ViewSortGroup.GroupByName,
		DetailListType.DateModified => ViewSortGroup.GroupByDateModified,
		DetailListType.Type => ViewSortGroup.GroupByType,
		DetailListType.FileSize => ViewSortGroup.GroupByFileSize,
		_ => ViewSortGroup.GroupByNone
	};

	public FileViewType FileViewType {
		get => fileViewType;
		set {
			if (fileViewType != value) {
				fileViewType = value;
				StageChange();
				UpdateUI(nameof(FileViewTypeIndex));
			}
		}
	}
	private FileViewType fileViewType;

	/// <summary>
	/// 用于绑定到下拉按钮
	/// </summary>
	public ViewSortGroup FileViewTypeIndex => FileViewType switch {
		FileViewType.Icons when ItemWidth > 160d && ItemHeight > 200d => ViewSortGroup.LargeIcons,
		FileViewType.Icons when ItemWidth > 100d && ItemHeight > 130d => ViewSortGroup.MediumIcons,
		FileViewType.Icons => ViewSortGroup.SmallIcons,
		FileViewType.List => ViewSortGroup.List,
		FileViewType.Details => ViewSortGroup.Details,
		FileViewType.Tiles => ViewSortGroup.Tiles,
		FileViewType.Content => ViewSortGroup.Content,
		_ => ViewSortGroup.Details
	};

	public Size ItemSize {
		get => new(ItemWidth <= 0 ? double.NaN : ItemWidth, ItemHeight <= 0 ? double.NaN : ItemHeight);
		set {
			if (double.IsNaN(value.Width)) {
				value.Width = 0;
			}
			if (double.IsNaN(value.Height)) {
				value.Height = 0;
			}
			if (!ItemWidth.Equals(value.Width) || !ItemHeight.Equals(value.Height)) {
				ItemWidth = value.Width;
				ItemHeight = value.Height;
				StageChange();
				StageChange(nameof(FileViewTypeIndex));
			}
		}
	}

	public double ItemWidth { get; set; }

	public double ItemHeight { get; set; }

	/// <summary>
	/// 单列编码长度：1 字节枚举 + 8 字节 double
	/// </summary>
	private const int DetailListLength = sizeof(DetailListType) + sizeof(double);

	/// <summary>
	/// 解码结果的缓存，配合 <see cref="cachedDetailListsData"/> 使用（见 getter）
	/// </summary>
	private List<DetailList>? detailListsCache;

	/// <summary>
	/// 缓存对应的原始数据引用（DetailListsData 只会整体替换、不会原地改写，故引用比较即可判断失效）
	/// </summary>
	private byte[]? cachedDetailListsData;

	public List<DetailList>? DetailLists {
		get {
			// 每次访问都解码会被 WPF 绑定/列转换器反复调用（每次分配一批 DetailList）。
			// 原始数据引用未变则直接返回缓存；赋新值（EncodeData 重新分配数组）或来自数据库时自动失效
			if (!ReferenceEquals(cachedDetailListsData, DetailListsData)) {
				cachedDetailListsData = DetailListsData;
				detailListsCache = DecodeData();
			}
			return detailListsCache;
		}
		set {
			EncodeData(value);
			StageChange();
		}
	}

	/// <summary>
	/// v1.2.9（B4B-49）：列序列化数据。列语义见 FileViewSqliteContext 的硬编码 schema——
	/// 列的持久化由 FileViewSqliteContext 的 SQL 定义，增删字段须同步修改 DB 层。
	/// </summary>
	public byte[]? DetailListsData { get; set; }

	private void EncodeData(IReadOnlyCollection<DetailList>? detailLists) {
		if (detailLists == null || detailLists.Count == 0) {
			DetailListsData = null;
		} else {
			DetailListsData = new byte[detailLists.Sum(l => l.Length)];
			var index = 0;
			foreach (var detailList in detailLists) {
				detailList.Encode(DetailListsData.AsSpan(index, detailList.Length));
				index += detailList.Length;
			}
		}
	}

	private List<DetailList>? DecodeData() {
		var data = DetailListsData;
		if (data == null || data.Length == 0) {
			return null;
		}
		if (data.Length % DetailListLength != 0) {
			// 数据损坏（例如旧版本只写 2 字节 double 留下的残留）：继续按固定长度解码会越界读，
			// 这里直接放弃，调用方按"无自定义列"处理
			return null;
		}
		var detailLists = new List<DetailList>(data.Length / DetailListLength);
		// v1.4.7（PF-045）：上面已保证 data.Length 是 DetailListLength 的整数倍，
		// 原 while (index + DetailListLength <= data.Length) 的边界判断是冗余的，直接按步长遍历
		for (var index = 0; index < data.Length; index += DetailListLength) {
			var list = new DetailList();
			list.Decode(data.AsSpan(index, DetailListLength));
			detailLists.Add(list);
		}
		return detailLists;
	}

	public void CommitChange() {
		List<string> changed;
		lock (changedPropertiesName) {
			changed = changedPropertiesName.ToList();
			changedPropertiesName.Clear();
		}
		// 事件移出锁外触发：PropertyChanged 订阅者若访问 changedPropertiesName 会死锁
		foreach (var changedName in changed) {
			UpdateUI(changedName);
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	[NotifyPropertyChangedInvocator]
	protected virtual void UpdateUI([CallerMemberName] string propertyName = null!) {
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}

	public bool StageChangeEnabled { get; init; }

	/// <summary>
	/// 暂存更改
	/// </summary>
	/// <param name="propertyName"></param>
	private void StageChange([CallerMemberName] string propertyName = null!) {
		if (StageChangeEnabled) {
			lock (changedPropertiesName) {
				changedPropertiesName.Add(propertyName);
			}
		}
	}

	/// <summary>
	/// 将所有属性标记为已更改
	/// </summary>
	public void StageAllChanges() {
		if (StageChangeEnabled) {
			StageChange(nameof(FullPath));
			StageChange(nameof(PathType));
			StageChange(nameof(SortBy));
			StageChange(nameof(IsAscending));
			StageChange(nameof(GroupBy));
			StageChange(nameof(FileViewType));
			StageChange(nameof(ItemSize));
			// 视图订阅的是 DetailLists（FileListView.OnFileViewPropertyChanged），
			// 原实现暂存 DetailListsData 通知不到，列定义不会重建
			StageChange(nameof(DetailLists));
			// 以下三个派生索引属性直接绑定在 View/排序/分组下拉菜单的选中态上（见 FileViewGrid.xaml、
			// FileListView.xaml），但不在任何 setter 的暂存链上：方法名叫"暂存所有更改"却漏掉它们，
			// 只改字段的批量加载场景不会刷新菜单选中态，故一并暂存
			StageChange(nameof(SortByIndex));
			StageChange(nameof(GroupByIndex));
			StageChange(nameof(FileViewTypeIndex));
		}
	}

	public class SortByComparer : IComparer {
		/// <summary>
		/// Windows 资源管理器同款自然排序（数字段按数值比较："2" &lt; "10"，忽略大小写）
		/// </summary>
		[DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
		private static extern int StrCmpLogicalW(string psz1, string psz2);

		private readonly Func<FileListViewItem, FileListViewItem, int> compare;
		private readonly int sign;

		public SortByComparer(DetailListType sortBy, bool isAscending) {
			sign = isAscending ? 1 : -1;
			// 比较逻辑在构造时按 SortBy 定好（排序期间 Compare 被调用 O(N log N) 次，免去每次 switch 判断）
			compare = sortBy switch {
				DetailListType.Type => static (a, b) => string.Compare(a.Type, b.Type, StringComparison.Ordinal),
				DetailListType.FileSize => static (a, b) => a.FileSize.CompareTo(b.FileSize),
				// 日期升序排序：非 FileSystemItem（没有日期概念）统一按 DateTime.MaxValue 处理，排到最后。
				// 原实现对这些项回退成名称比较，破坏了比较关系的传递性
				// （a<b 按日期、b<c 按名称……排序结果随机且各视图排序不一致）。
				// 日期相同时再用名称做次级键：字典序（日期, 名称）仍是全序，传递性成立
				DetailListType.DateModified => static (a, b) => {
					var dateA = a is FileSystemItem f1 ? f1.DateModified : DateTime.MaxValue;
					var dateB = b is FileSystemItem f2 ? f2.DateModified : DateTime.MaxValue;
					var dateCompare = dateA.CompareTo(dateB);
					return dateCompare != 0 ? dateCompare : StrCmpLogicalW(a.Name, b.Name);
				},
				// v1.2.19（M2）：创建日期排序（与修改日期同一比较模型：非文件系统项排最后，同日按名称次级键）
				DetailListType.DateCreated => static (a, b) => {
					var dateA = a is FileSystemItem f1 ? f1.DateCreated : DateTime.MaxValue;
					var dateB = b is FileSystemItem f2 ? f2.DateCreated : DateTime.MaxValue;
					var dateCompare = dateA.CompareTo(dateB);
					return dateCompare != 0 ? dateCompare : StrCmpLogicalW(a.Name, b.Name);
				},
				_ => static (a, b) => StrCmpLogicalW(a.Name, b.Name)
			};
		}

		public int Compare(object? x, object? y) {
			if (x is FileListViewItem i1 && y is FileListViewItem i2) {
				if (i1.IsFolder != i2.IsFolder) {
					return i1.IsFolder ? -sign : sign;  // 原：±1 再整体取反，此处合并符号，结果一致
				}
				return sign * compare(i1, i2);
			}
			// 非列表项（含 null）不再抛 NotImplementedException：排序过程中抛异常会中断整个排序、
			// 让列表渲染失败。这里退化为"视为相等"，保证排序总能完成
			if (ReferenceEquals(x, y)) {
				return 0;
			}
			if (x is null) {
				return -1;
			}
			if (y is null) {
				return 1;
			}
			return 0;
		}
	}
}