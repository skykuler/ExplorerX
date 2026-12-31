using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using ExplorerX.Utils;
using HandyControl.Controls;

namespace ExplorerX.Models;

/// <summary>
/// 硬盘驱动器
/// </summary>
public sealed class DiskDriveItem : FolderItem {
	public DriveInfo Drive { get; }

	/// <summary>
	/// 卷标友好名称的缓存。DisplayText 绑定在视图上（每次绑定求值都会读卷标，可能触发磁盘 IO），
	/// 故在 LoadAttributes（后台线程）中取一次缓存；重命名后立刻刷新缓存（见 InternalRename）
	/// </summary>
	private string? friendlyName;

	/// <summary>
	/// 懒加载（LoadAttributes）完成前先用盘符（如 "C:\"）占位。
	/// 原实现回退到 DriveUtils.GetFriendlyName：它会读 Drive.IsReady/VolumeLabel（真实磁盘 IO），
	/// 而该 getter 由绑定在 UI 线程求值——首次渲染驱动器列表时会同步查询每个盘；
	/// 后台缓存好卷标后会 OnPropertyChanged(nameof(DisplayText)) 刷新
	/// </summary>
	public override string DisplayText => friendlyName ?? Drive.Name;

	public long FreeSpace { get; private set; }

	public long TotalSpace { get; private set; }

	/// <summary>
	/// 使用占比
	/// </summary>
	public double PercentFull => TotalSpace <= 0 ? 0 : (double)(TotalSpace - FreeSpace) / TotalSpace;  // 原 -1 判断：TotalSpace==0（空盘/光驱）时除零得 NaN

	/// <summary>
	/// 使用占比的进度条颜色。原实现每次取值都 new SolidColorBrush（绑定每次求值都会分配一个画刷，
	/// 且新画刷会被 WPF 视为新对象触发重绘）。现按 5% 粒度缓存已冻结的画刷（最多 21 个），
	/// 冻结后画刷可跨线程安全复用
	/// </summary>
	public Brush ProgressBarBackground {
		get {
			var percentFull = PercentFull;
			if (percentFull <= 0.8d) {
				return NormalProgressBrush;
			}
			var step = (int)Math.Round((percentFull - 0.8d) * 100d);
			step = Math.Clamp(step, 0, ProgressColors.Length - 1);
			// 绑定求值发生在 UI 线程，无需加锁
			return ProgressColors[step] ??= BrushHelper.CreateFrozenBrush(GradientColor.Eval(step / (double)(ProgressColors.Length - 1)));
		}
	}

	/// <summary>
	/// 空间概览文本（"可用 xxx, 总计 xxx"）。原实现每次绑定求值都要做 3 次本地化查找和多次字符串格式化（分配新串），
	/// 列表滚动时会被反复调用；现与 friendlyName 一样在 LoadAttributes（后台线程）中算好缓存，
	/// 缓存前返回空串占位（避免 null）
	/// </summary>
	public string SpaceOverviewString => spaceOverviewString ?? string.Empty;

	private string? spaceOverviewString;

	private static readonly SolidColorBrush NormalProgressBrush = BrushHelper.CreateFrozenBrush(Colors.ForestGreen);

	/// <summary>
	/// ProgressBarBackground 的颜色缓存（下标即 (占比-0.8) 的百分比档位）
	/// </summary>
	private static readonly SolidColorBrush?[] ProgressColors = new SolidColorBrush[21];

	private static readonly Gradient GradientColor = new(Colors.ForestGreen, Colors.OrangeRed, Colors.Red);

	public DiskDriveItem(DriveInfo drive) : base(new DirectoryInfo(drive.Name), LoadDetailsOptions.Default) {
		Drive = drive;
		FullPath = drive.Name;
		IsFolder = true;
		TotalSpace = -1;
		Name = drive.Name;
	}

	protected override void LoadAttributes() {
		Type = DriveUtils.GetTypeDescription(Drive);
		if (Drive.IsReady) {
			TotalSpace = Drive.TotalSize;
			FreeSpace = Drive.AvailableFreeSpace; // 考虑用户配额
		} else {
			TotalSpace = -1;
		}
		// 缓存卷标友好名称（DisplayText 绑定需要，见字段注释）
		friendlyName = DriveUtils.GetFriendlyName(Drive);
		// 缓存空间概览文本（必须在 FreeSpace/TotalSpace 赋值之后计算，见字段注释）
		// v1.2.9：B4A-57 —— 未就绪驱动器（空光驱/读卡器等）的 TotalSpace=-1 是哨兵而非真实容量：
		// 原实现把哨兵直接格式化进文本（FormatByteSize 对负数返回空串），概览显示成"可用 , 总计 "。
		// 未就绪时改用现有 DriveIsNotReady 资源文案（GetRenameName 对同一场景也在用它）
		spaceOverviewString = Drive.IsReady
			? $"{"Available: ".L()}{FileUtils.FormatByteSize(FreeSpace)}{", ".L()}{"Total: ".L()}{FileUtils.FormatByteSize(TotalSpace)}"
			: "DriveIsNotReady".L();
		OnPropertyChanged(nameof(DisplayText));
		OnPropertyChanged(nameof(FreeSpace));
		OnPropertyChanged(nameof(TotalSpace));
		OnPropertyChanged(nameof(PercentFull));
		OnPropertyChanged(nameof(ProgressBarBackground));
		OnPropertyChanged(nameof(SpaceOverviewString));
	}

	protected override void LoadIcon() {
		Icon = IconHelper.GetDriveThumbnail(Drive.Name);
	}

	// 原有一个无参数的 EnumerateItems()（恒抛 NotImplementedException）已删除：
	// 全项目无调用点，真正的枚举入口是基类 FolderItem.EnumerateItems(selectedPath, options, out selectedItem, token)

	public override string? GetRenameName() {
		if (Drive.IsReady) {
			return string.IsNullOrWhiteSpace(Drive.VolumeLabel) ? Type ?? string.Empty : Drive.VolumeLabel;
		}
		MessageBox.Error("DriveIsNotReady".L());
		return null;
	}

	protected override bool InternalRename(string newName) {
		Drive.VolumeLabel = newName;
		// 卷标已变：刷新缓存并通知绑定，否则列表仍显示旧名称
		friendlyName = DriveUtils.GetFriendlyName(Drive);
		OnPropertyChanged(nameof(DisplayText));
		return true;
	}

	private class Gradient {
		private readonly int segmentLength;
		private readonly HsvColor[] colors;

		public Gradient(params Color[] colors) {
			Debug.Assert(colors is { Length: > 1 });
			this.colors = new HsvColor[colors.Length];
			for (var i = 0; i < colors.Length; i++) {
				this.colors[i] = new HsvColor(colors[i]);
			}
			segmentLength = colors.Length - 1;
		}

		public Color Eval(double v) {
			switch (v) {
			case <= 0d:
				return colors[0].ToRgb();
			case >= 1d:
				return colors[^1].ToRgb();
			default:
				var j = v * segmentLength;
				var i = (int)j;
				return HsvColor.Lerp(colors[i], colors[i + 1], j - i);
			}
		}
	}
}
