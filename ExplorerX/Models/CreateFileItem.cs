using System;                        // v1.3.5：图标加载补 try/catch 需要 Exception
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using ExplorerX.Utils;
using Microsoft.Win32;
using static ExplorerX.Utils.IconHelper;

namespace ExplorerX.Models;

/// <summary>
/// 新建 一个文件
/// </summary>
public class CreateFileItem : NotifyPropertyChangedBase {
	public static CreateFileItem NoExtension { get; } = new(string.Empty, false) {
		Description = "File".L(),
		Icon = UnknownFileDrawingImage
	};

	public ImageSource? Icon { get; protected set; }

	public string? Description { get; protected set; }

	/// <summary>
	/// 拓展名，如.txt
	/// </summary>
	public string Extension { get; }

	protected CreateFileItem(string extension, bool createIcon = true) {
		Extension = extension;
		if (createIcon) {
			// v1.3.5（P2 修复）：原实现无 try/catch —— GetSmallIcon 可抛（图标加载线程/Dispatcher
			// 已关闭时），任务异常无人观察，表现为"新建文件"菜单项的图标与描述静默缺失且无日志
			_ = Task.Run(() => {
				try {
					Icon = GetSmallIcon(extension, true);
					OnPropertyChanged(nameof(Icon));
					Description = FileUtils.GetFileTypeDescription(extension);
					OnPropertyChanged(nameof(Description));
				} catch (Exception ex) {
					App.Log("[CreateFileItem] 图标/描述加载失败（忽略）: " + extension + " | " + ex.Message);
				}
			});
		}
	}

	/// <summary>
	/// 自动枚举文件获取下一个可以创建的文件
	/// </summary>
	/// <param name="path">文件夹路径</param>
	/// <returns>创建的文件名，不包括路径</returns>
	public virtual string GetCreateName(string path) {
		return FileUtils.GetNewFileName(path, $"{"New".L()} {Description}{Extension}");
	}

	public virtual bool Create(string path, string fileName) {
		var filePath = Path.Combine(path, fileName);
		if (File.Exists(filePath)) {
			return false;
		}
		File.Create(filePath).Dispose();
		return true;
	}

	public static ObservableCollection<CreateFileItem> Items {
		get {
			if (items.Count == 0) {
				UpdateItems();
			}
			return items;
		}
	}

	// ReSharper disable once InconsistentNaming
	private static readonly ObservableCollection<CreateFileItem> items = new();

	public static void UpdateItems() {
		items.Clear();
		items.Add(CreateFolderItem.Singleton);
		items.Add(NoExtension);
		items.Add(new CreateFileItem(".txt"));
		// ShellNew 键或 Classes 值可能缺失（精简系统/注册表清理/未初始化）：
		// 原 `!` 只是编译期断言，运行时 null 会抛 NRE（"无法创建" + Object reference not set）
		if (Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew")?.GetValue("Classes") is string[] newItems) {
			foreach (var item in newItems) {
				if (!string.IsNullOrEmpty(item) && item[0] == '.') {
					switch (item) {
					case ".txt":
					case ".lnk":
					case ".library-ms":
						continue;
					default:
						items.Add(new CreateFileItem(item));
						break;
					}
				}
			}
		}
	}
}

/// <summary>
/// 新建文件夹
/// </summary>
internal class CreateFolderItem : CreateFileItem {
	public static CreateFolderItem Singleton { get; } = new();

	private CreateFolderItem() : base(string.Empty, false) {
		Icon = EmptyFolderDrawingImage;
		Description = "Folder".L();
	}

	public override string GetCreateName(string path) {
		return FileUtils.GetNewFileName(path, "NewFolder".L());
	}

	public override bool Create(string path, string folderName) {
		var folderPath = Path.Combine(path, folderName);
		if (Directory.Exists(folderPath)) {
			return false;
		}
		Directory.CreateDirectory(folderPath);
		return true;
	}
}