using System;
using System.IO;
using ExplorerX.Utils;

namespace ExplorerX.Models;

public class FileItem : FileSystemItem {
	// v1.2.9：B4A-12 —— 以下四个属性供 FileListView.xaml 右键菜单的
	// "(models:FileItem.IsExecutable)" 等 type-qualified 绑定消费（Open/Run/RunAsAdmin/Edit/Extract/OpenDirectory
	// 菜单项的 Visibility 显隐）。经沙箱实验（.NET WPF，复刻 ContextMenu+附加属性+type-qualified 第二段）实测：
	// type-qualified 段对公共实例 CLR 属性可直接解析并反射求值，绑定 Status=Active 且值正确——原判
	// "绑定解析失败"不成立。故不做 DP 化：本继承链基类非 DependencyObject，且实例在后台枚举线程创建
	// （FileTabViewModel.LoadDirectoryCoreAsync 的 Task.Run → FileSystemItemEnumerator.TransformEntry），
	// 改 DO 的线程亲和会让 UI 线程读取直接抛异常，比现状更糟。
	// 变更通知契约：IsExecutable/IsEditable/IsZip 完全由 FullPath 决定，FullPath 为 init-only（仅构造期可写），
	// 生命周期内不变，故无需通知；IsLink 还依赖懒加载填充的 isLink 字段，该字段变化时发通知（见 LoadAttributes）。
	/// <summary>
	/// 是否是可执行文件
	/// </summary>
	public bool IsExecutable => FileUtils.IsExecutable(FullPath);

	/// <summary>
	/// 是否为文本文件
	/// </summary>
	public bool IsEditable => FileUtils.IsEditable(FullPath);

	// 先判长度再匹配：路径不足 4 字符时切片 [^4..] 会越界；后缀比较忽略大小写（.ZIP/.LNK 同样要识别）
	public bool IsZip => FullPath.Length > 4 && FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// 是否为.lnk文件或符号链接/联接点。
	/// .lnk 后缀是纯字符串判断（无 IO）；"是否符号链接"的结论由 LoadAttributes（后台线程）缓存到字段——
	/// 原实现在 getter 中直接访问 FileInfo.LinkTarget，该属性每次访问都会查询文件系统的重解析点（真实磁盘 IO），
	/// 而 IsLink 绑定在右键菜单上，会在 UI 线程触发 IO
	/// </summary>
	public bool IsLink => FullPath.Length > 4 && FullPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || isLink;

	private bool isLink;

	public override string DisplayText => Name;

	protected FileItem() : base(false) { }

	public FileItem(FileInfo fileInfo, LoadDetailsOptions options) : base(fileInfo, false, options) {
		FileSize = -1;
	}

	protected override void LoadAttributes() {
		if (FileSystemInfo == null) {
			return;
		}
		FileSystemInfo.Refresh();
		var type = FileUtils.GetFileTypeDescription(FileSystemInfo.Extension);
		if (string.IsNullOrEmpty(type)) {
			Type = "UnknownType".L();
		} else {
			Type = type;
		}
		FileSize = ((FileInfo)FileSystemInfo).Length;
		DateModified = FileSystemInfo.LastWriteTime;
		DateCreated = FileSystemInfo.CreationTime;
		// 缓存"是否符号链接/联接点"（见 IsLink 注释）。REPARSE_POINT 标志取自上面已初始化的属性缓存（零额外 IO），
		// 仅对链接类文件才查询 LinkTarget，避免给每个普通文件都增加一次系统调用
		if (FileSystemInfo is FileInfo fileInfo && fileInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)) {
			var isLinkNow = fileInfo.LinkTarget is { };
			if (isLink != isLinkNow) {
				isLink = isLinkNow;
				// v1.2.9：B4A-12 —— IsLink 绑定（"打开目录"菜单项）依赖该字段，懒加载在后台线程完成，
				// 赋值后必须发通知才能让已打开的绑定重估（实验证实：对 type-qualified CLR 属性段发 INPC 通知可驱动刷新）
				OnPropertyChanged(nameof(IsLink));
			}
		}
		if (FileSystemInfo.Attributes.HasFlag(FileAttributes.Hidden)) {
			Opacity = 0.5d;
		}
	}

	protected override void LoadIcon() {
		if (Options.UseLargeIcon) {
			Icon = IconHelper.GetPathThumbnail(FullPath);
		} else {
			Icon = IconHelper.GetSmallIcon(FullPath, false);
		}
	}
}