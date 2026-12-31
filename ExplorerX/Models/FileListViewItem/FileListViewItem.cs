using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using ExplorerX.Utils;
using ExplorerX.Views.Controls;

namespace ExplorerX.Models;

/// <summary>
/// 所有可以显示在<see cref="FileListView"/>中的项目的基类
/// </summary>
public abstract class FileListViewItem : INotifyPropertyChanged {
	protected FileListViewItem(bool isFolder, LoadDetailsOptions options) {
		FullPath = "$Unknown";
		Name = string.Empty;

		defaultIcon = isFolder ? IconHelper.FolderDrawingImage : IconHelper.UnknownFileDrawingImage;
		Options = options;
		This = this;
	}

	protected FileListViewItem(string fullPath, string name, bool isFolder, LoadDetailsOptions options) {
		FullPath = fullPath;
		Name = name;
		defaultIcon = isFolder ? IconHelper.FolderDrawingImage : IconHelper.UnknownFileDrawingImage;
		Options = options;
		This = this;
	}

	protected FileListViewItem(string fullPath, string name, ImageSource? defaultIcon, LoadDetailsOptions options) {
		FullPath = fullPath;
		Name = name;
		this.defaultIcon = defaultIcon;
		Options = options;
		This = this;
	}

	/// <summary>
	/// 图标，自动更新UI
	/// </summary>
	public ImageSource? Icon {
		get {
			if (icon != null) {
				return icon;
			}
			if (!iconLoading) {  // 加载失败（icon 仍 null）不再每次访问都重复 Task.Run
				iconLoading = true;
				LazyLoad();
			}
			return defaultIcon;
		}
		protected set {
			if (icon != value) {
				icon = value;
				OnPropertyChanged();
			}
		}
	}

	private ImageSource? icon;
	private bool iconLoading;

	protected readonly ImageSource? defaultIcon;

	/// <summary>
	/// 懒加载（图标 + 文件属性）的并发闸门。
	/// 大目录快速滚动时会有成百上千项同时请求加载，若不加限制会瞬间占满线程池，
	/// 拖慢 UI 相关任务与其它异步操作；此处限制为处理器核心数，超出部分排队。
	/// v1.2.9：B4A-56 —— 静态信号量从不 Dispose：随进程存活、无独占资源（仅计数），
	/// 进程退出由 OS 统一回收，属可接受的进程级单例（App.OnExit 手动释放需改 App.xaml.cs，不属本簇范围）
	/// </summary>
	private static readonly SemaphoreSlim LazyLoadGate = new(Math.Max(2, Environment.ProcessorCount));

	/// <summary>
	/// 当get_Icon的时候运行（后台线程加载图标和详细信息）
	/// </summary>
	protected virtual void LazyLoad() {
		Task.Run(async () => {
			await LazyLoadGate.WaitAsync().ConfigureAwait(false);
			try {
				LoadIcon();
				LoadAttributes();
			} catch {
				// 图标/属性加载失败时忽略（文件可能已被删除、权限不足等）
			} finally {
				LazyLoadGate.Release();
			}
		});
	}

	public double Opacity {
		get => opacity;
		set {
			// ReSharper disable once CompareOfFloatsByEqualityOperator
			if (opacity != value) {
				opacity = value;
				OnPropertyChanged();
			}
		}
	}

	private double opacity = 1d;

	/// <summary>
	/// v1.2.19（M3）：是否处于"已剪切待粘贴"状态（列表中以半透明显示，对齐资源管理器视觉反馈）。
	/// 视觉由 FileListView.xaml 的 ListViewItem 容器样式（IsCut DataTrigger）实现；
	/// 状态记录与批量套用见 <see cref="Utils.CutStateTracker"/>。
	/// </summary>
	public bool IsCut {
		get => isCut;
		set {
			if (isCut != value) {
				isCut = value;
				OnPropertyChanged();
			}
		}
	}

	private bool isCut;

	/// <summary>
	/// 完整路径不为空
	/// </summary>
	public string FullPath { get; protected init; }
	
	public abstract string DisplayText { get; }

	/// <summary>
	/// 名称，自动更新UI。重命名/懒加载修正后视图（列表、导航提示、历史记录）需要刷新，
	/// 名称变化时通知绑定更新。
	/// </summary>
	public string Name {
		get => name;
		set {
			if (name != value) {
				name = value;
				OnPropertyChanged();
			}
		}
	}

	private string name = string.Empty;

	/// <summary>
	/// 类型描述，自动更新UI
	/// </summary>
	public string? Type {
		get => type;
		protected set {
			if (type != value) {
				type = value;
				OnPropertyChanged();
			}
		}
	}

	private string? type;
	
	public long FileSize {
		get => fileSize;
		protected set {
			if (fileSize != value) {
				fileSize = value;
				OnPropertyChanged();
			}
		}
	}

	private long fileSize;
	
	/// <summary>
	/// 是否为文件夹，自动更新UI（懒加载/图标修正后可能与构造时的推断不同，绑定需要刷新）
	/// </summary>
	public bool IsFolder {
		get => isFolder;
		protected set {
			if (isFolder != value) {
				isFolder = value;
				OnPropertyChanged();
			}
		}
	}

	private bool isFolder;

	/// <summary>
	/// 是否选中。声明为 virtual：FolderOnlyItem（侧边栏树节点）需要覆盖该属性（树不支持选中）。
	/// 原实现为非虚属性，子类只能用 new 隐藏——通过基类引用访问时会读写基类字段，
	/// 与通过子类引用访问的语义不一致
	/// </summary>
	public virtual bool IsSelected {
		get => isSelected;
		set {
			if (isSelected != value) {
				isSelected = value;
				OnPropertyChanged();
			}
		}
	}

	private bool isSelected;

	#region v1.2.12：内联重命名状态（Windows 风格原地改名）

	/// <summary>
	/// 是否处于内联编辑态（名称单元格显示输入框而非文本）。
	/// 状态放在数据对象上（而非视图元素），与虚拟化容器回收解耦：
	/// 行滚出视口再滚回时编辑框按此状态重建（编辑期间滚动会被提交，见 FileListView）
	/// </summary>
	public bool IsRenaming {
		get => isRenaming;
		set {
			if (isRenaming != value) {
				isRenaming = value;
				OnPropertyChanged();
			}
		}
	}

	private bool isRenaming;

	/// <summary>
	/// 编辑中的文本（编辑框双向绑定；提交/取消完成后由 ViewModel 清空）
	/// </summary>
	public string? RenameText {
		get => renameText;
		set {
			if (renameText != value) {
				renameText = value;
				OnPropertyChanged();
			}
		}
	}

	private string? renameText;

	/// <summary>
	/// 进入编辑时的选中长度（-1 = 全选；文件为主名部分长度，不含扩展名——Windows 行为）
	/// </summary>
	public int RenameSelectLength {
		get => renameSelectLength;
		set {
			if (renameSelectLength != value) {
				renameSelectLength = value;
				OnPropertyChanged();
			}
		}
	}

	private int renameSelectLength = -1;

	#endregion

	/// <summary>
	/// 加载文件的各项属性
	/// </summary>
	protected abstract void LoadAttributes();

	protected abstract void LoadIcon();

	#region 文件重命名
	/// <summary>
	/// 获取刚开始重命名时的文件名，如果失败，返回null
	/// </summary>
	/// <returns></returns>
	public abstract string? GetRenameName();

	/// <summary>
	/// 重命名，返回实际是否执行；错误抛异常
	/// </summary>
	public bool Rename(string newName) {
		if (string.IsNullOrWhiteSpace(newName)) {
			return false;
		}
		newName = newName.Trim();
		if (!FileUtils.IsProhibitedFileName(newName, out _)) {
			if (newName != Name) {
				return InternalRename(newName);
			}
		}
		return false;
	}

	/// <summary>
	/// 重命名，错误抛异常
	/// </summary>
	protected abstract bool InternalRename(string newName);

	#endregion

	public override string ToString() {
		return FullPath;
	}

	public override int GetHashCode() {
		return FullPath.GetHashCode();
	}

	// v1.2.9：B4A-45 —— 集合去重语义复核：Items（UseHashSet=true）与 SelectedItems 中的 HashSet<FileListViewItem>
	// 走 EqualityComparer<T>.Default；本类未实现 IEquatable<T>，实际调用本方法（object.Equals 虚方法）+ GetHashCode()，
	// FullPath 值比较语义由此生效。原强类型重载 Equals(FileListViewItem) 经全树 grep 复核零调用点且无 null 守卫，删除；
	// 若未来实现 IEquatable<T>，必须保持与本方法一致的 FullPath 值语义并补 null 守卫
	public override bool Equals(object? other) {
		return other is FileListViewItem i && i.FullPath == FullPath;
	}

	/// <summary>
	/// 加载详细信息时的设置，例如是否使用大图标
	/// </summary>
	public class LoadDetailsOptions {
		public static LoadDetailsOptions Default { get; } = new();

		public bool UseLargeIcon { get; set; }
	}

	protected LoadDetailsOptions Options { get; }

	/// <summary>
	/// 用于更新绑定到自身的东西。
	/// v1.2.9：B4A-44 —— 复核后保留：FileListView.xaml:125-126 仍有 2 处
	/// {Binding This, Converter={StaticResource FileListViewItemDetails0/1Converter}} 消费者（视图摘要文本），
	/// 它们依赖每次属性变更附带的 nameof(This) 通知触发转换器重算；删除会令这两处绑定永不刷新，
	/// 并非"零消费的通知开销"
	/// </summary>
	public FileListViewItem This { get; }

	/// <summary>v1.4.7（PF-011）：图标是否已实际加载（不触发 LazyLoad 的只读快照——视图切换预取只刷已加载项）</summary>
	internal bool IsIconLoaded => icon != null;

	/// <summary>v1.4.7（PF-015）：PropertyChangedEventArgs 静态缓存（同一属性名所有项复用同一实例，免去每次 new）</summary>
	private static readonly ConcurrentDictionary<string, PropertyChangedEventArgs> EventArgsCache = new();

	private static readonly PropertyChangedEventArgs ThisEventArgs = new(nameof(This));

	private static PropertyChangedEventArgs GetEventArgs(string? propertyName) {
		return EventArgsCache.GetOrAdd(propertyName ?? string.Empty, static name => new PropertyChangedEventArgs(name));
	}

	/// <summary>v1.4.7（PF-015）：后台线程待派发的属性名队列（置脏 + 已排队跳过 → 合并一次 BeginInvoke）</summary>
	private List<string?>? pendingNotifications;

	/// <summary>v1.4.7（PF-015）：1 = 已排入一次 BeginInvoke 派发（0/1）</summary>
	private int notifyScheduled;

	public event PropertyChangedEventHandler? PropertyChanged;

	public void OnPropertyChanged([CallerMemberName] string? propertyName = null) {
		if (Application.Current?.Dispatcher.CheckAccess() != false) {
			// UI 线程（或非 WPF 环境）：直接通知
			var handler = PropertyChanged;
			if (handler == null) {
				return;
			}
			handler(this, GetEventArgs(propertyName));
			handler(this, ThisEventArgs);
		} else {
			// 后台线程（图标/属性在 LazyLoad 的后台任务中加载）：并入待派发集合；只有第一个才排一次
			// BeginInvoke（原实现每次属性变更各排一个 BeginInvoke，整表刷新 20k 项 = 4~5 万个回调）
			lock (this) {
				(pendingNotifications ??= new List<string?>(2)).Add(propertyName);
			}
			if (Interlocked.Exchange(ref notifyScheduled, 1) == 0) {
				Application.Current.Dispatcher.BeginInvoke(DrainBackgroundNotifications);
			}
		}
	}

	/// <summary>
	/// v1.4.7（PF-015）：UI 线程派发后台累积的通知（每个属性名各一次 + This 一次，与逐次通知的订阅者语义一致）。
	/// 循环直到队列为空再复位标志，期间新到的通知不会被丢。
	/// </summary>
	private void DrainBackgroundNotifications() {
		try {
			while (true) {
				string?[] names;
				lock (this) {
					if (pendingNotifications == null || pendingNotifications.Count == 0) {
						Interlocked.Exchange(ref notifyScheduled, 0);
						return;   // 在锁内置 0：此后任何 Add 都必然看到 0 并重新调度
					}
					names = pendingNotifications.ToArray();
					pendingNotifications.Clear();
				}
				var handler = PropertyChanged;
				if (handler != null) {
					foreach (var name in names) {
						handler(this, GetEventArgs(name));
					}
					handler(this, ThisEventArgs);
				}
			}
		} catch {
			// 订阅者异常不得让 notifyScheduled 永久卡在 1（否则后续通知全部丢失）
			Interlocked.Exchange(ref notifyScheduled, 0);
			throw;
		}
	}
}

public class FileItemAttach {
	public static readonly DependencyProperty FileItemProperty = DependencyProperty.RegisterAttached(
		"FileItem", typeof(FileListViewItem), typeof(FileItemAttach), new PropertyMetadata(default(FileListViewItem)));

	// v1.4.7（PF-043）：SetFileItem 零调用（代码一律 SetValue(FileItemProperty, …)）已删除；
	// GetFileItem 保留——FileListView.xaml 多处用 (models:FileItemAttach.FileItem) 路径绑定，需要该访问器
	public static FileListViewItem GetFileItem(DependencyObject element) {
		return (FileListViewItem)element.GetValue(FileItemProperty);
	}
}
