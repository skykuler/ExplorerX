using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using ExplorerX.Utils;
using HandyControl.Controls;

namespace ExplorerX.Views.Controls;

/// <summary>
/// 拖放文件时，这个显示拖放的文件缩略图和操作
/// </summary>
public partial class DragFilesPreview {
	public static DragFilesPreview Singleton { get; } = new();

	public static bool IsShown { get; private set; }

	/// <summary>
	/// 是否为程序本身的拖放
	/// </summary>
	public static bool IsInternalDrag { get; set; }

	private static readonly DragPreviewWindow DragPreviewWindow;

	public string? Destination {
		get => destination;
		set {
			if (destination != value) {
				destination = value;
				FormatOperation();
			}
		}
	}

	private string? destination;

	public DragDropEffects Icon {
		get => icon;
		set {
			if (icon != value) {
				icon = value;
				switch (value) {
				case DragDropEffects.Copy:
					CopyPath.Visibility = Visibility.Visible;
					MovePath.Visibility = Visibility.Collapsed;
					LinkPath.Visibility = Visibility.Collapsed;
					break;
				case DragDropEffects.Move:
					CopyPath.Visibility = Visibility.Collapsed;
					MovePath.Visibility = Visibility.Visible;
					LinkPath.Visibility = Visibility.Collapsed;
					break;
				case DragDropEffects.Link:
					CopyPath.Visibility = Visibility.Collapsed;
					MovePath.Visibility = Visibility.Collapsed;
					LinkPath.Visibility = Visibility.Visible;
					break;
				}
			}
		}
	}

	private DragDropEffects icon;

	public DragDropEffects DragDropEffect {
		get => dragDropEffect;
		set {
			if (dragDropEffect == value) {
				return;
			}
#if DEBUG
			Trace.WriteLine(value);
#endif
			Icon = value;
			switch (value) {
			case DragDropEffects.Copy:
				OperationText = "DragCopyTo".L();
				OperationBorder.Visibility = Visibility.Visible;
				break;
			case DragDropEffects.Move:
				OperationText = "DragMoveTo".L();
				OperationBorder.Visibility = Visibility.Visible;
				break;
			case DragDropEffects.Link:
				OperationText = "DragLinkTo".L();
				OperationBorder.Visibility = Visibility.Visible;
				break;
			case DragDropEffects.All:  // 自定义
				OperationBorder.Visibility = Visibility.Visible;
				break;
			case DragDropEffects.Scroll:
				return;
			case DragDropEffects.None:
				OperationBorder.Visibility = Visibility.Collapsed;
				break;
			}
			dragDropEffect = value;
		}
	}

	private DragDropEffects dragDropEffect;

	public string? OperationText {
		get => operationText;
		set {
			if (operationText != value) {
				operationText = value;
				FormatOperation();
			}
		}
	}

	private string? operationText;

	private DragFilesPreview() {
		InitializeComponent();
	}

	static DragFilesPreview() {
		DragPreviewWindow = new DragPreviewWindow(Singleton, new Point(50, 100), 0.8, false);
	}

	/// <summary>
	/// 缩略图回填的代际号（v1.2.9 B4B-38）。
	/// 每次 SetFilePaths 递增；后台任务回填前校验代际未变，丢弃过期批次——
	/// 快速连续拖拽时旧批次的缩略图可能晚于新批次完成，会把旧文件的缩略图覆盖到新内容上
	/// （参照 MusicPreviewPopup 的 IsOpen && FilePath 校验模式）
	/// </summary>
	private int thumbnailGeneration;

	public void SetFilePaths(IList<string> filePaths) {
		DragCountTextBlock.Text = filePaths.Count.ToString();
		if (filePaths.Count < 3) {
			DragImage2Border.Visibility = Visibility.Collapsed;
			if (filePaths.Count < 2) {
				DragImage1Border.Visibility = Visibility.Collapsed;
			}
		}
		DragImage0.Source = DragImage1.Source = DragImage2.Source = null;
		var generation = ++thumbnailGeneration;  // v1.2.9 B4B-38：本次批次的代际号
		Task.Run(() => {
			// 异常保护：缩略图生成会访问文件系统（权限不足/文件被占用/损坏图片都会抛异常），
			// 未被观察的 Task 异常会在终结器线程重抛并可能终止进程
			try {
				var thumbnails = new ImageSource[filePaths.Count > 3 ? 3 : filePaths.Count];
				if (filePaths.Count > 0) {
					thumbnails[0] = GetPathThumbnail(filePaths[0]);
					Dispatcher.BeginInvoke(() => {
						if (generation != thumbnailGeneration) {
							return;  // 已开始新一批拖拽：丢弃过期缩略图
						}
						DragImage0.Source = thumbnails[0];
						DragImage0.Visibility = Visibility.Visible;
					});
					if (filePaths.Count > 1) {
						thumbnails[1] = GetPathThumbnail(filePaths[1]);
						Dispatcher.BeginInvoke(() => {
							if (generation != thumbnailGeneration) {
								return;  // 同上
							}
							DragImage1.Source = thumbnails[1];
							DragImage1Border.Visibility = Visibility.Visible;
						});
						if (filePaths.Count > 2) {
							// 最多只显示三个缩略图
							thumbnails[2] = GetPathThumbnail(filePaths[2]);
							Dispatcher.BeginInvoke(() => {
								if (generation != thumbnailGeneration) {
									return;  // 同上
								}
								DragImage2.Source = thumbnails[2];
								DragImage2Border.Visibility = Visibility.Visible;
							});
						}
					}
				}
			} catch (Exception e) {
				App.Log("[DragPreview] 生成拖拽缩略图失败: " + e.Message);
			}
		});
	}

	private static ImageSource GetPathThumbnail(string path) {
		if (path.Length == 3) {
			return IconHelper.GetDriveThumbnail(path);
		}
		if (Directory.Exists(path)) {
			return IconHelper.EmptyFolderDrawingImage;
		}
		return IconHelper.GetPathThumbnail(path);
	}

	private void FormatOperation() {
		OperationTextBlock.Inlines.Clear();
		if (operationText == null) {
			return;
		}
		var resources = Application.Current.Resources;
		var destBrush = (Brush)resources["LightPrimaryBrush"];
		var opBrush = (Brush)resources["PrimaryBrush"];
		if (operationText[0] == '*') {
			OperationTextBlock.Inlines.Add(new Run(Destination) { Foreground = destBrush });
			OperationTextBlock.Inlines.Add(new Run(operationText[1..]) { Foreground = opBrush });
		} else if (operationText[^1] == '*') {
			OperationTextBlock.Inlines.Add(new Run(operationText[..^1]) { Foreground = opBrush });
			OperationTextBlock.Inlines.Add(new Run(Destination) { Foreground = destBrush });
		} else {
			for (var i = 0; i < operationText.Length; i++) {
				if (operationText[i] == '*') {
					OperationTextBlock.Inlines.Add(new Run(operationText[..i]) { Foreground = opBrush });
					OperationTextBlock.Inlines.Add(new Run(Destination) { Foreground = destBrush });
					OperationTextBlock.Inlines.Add(new Run(operationText[(i + 1)..]) { Foreground = opBrush });
					break;
				}
			}
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void ShowPreview() {
		// v1.4.7（PF-029）：先 Show 再定位——MoveWithCursor 现在对隐藏窗直接返回（见 DragDropWindow.cs）；
		// 两步同一调用栈内完成，渲染前位置已更新，不会闪现旧位置
		DragPreviewWindow.Show();
		DragPreviewWindow.MoveWithCursor();
		IsShown = true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void HidePreview() {
		Singleton.DragImage0.Visibility = Visibility.Collapsed;
		DragPreviewWindow.Hide();
		IsShown = false;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void MoveWithCursor() {
		// v1.4.7（PF-029 / PF-043）：IsShown 此前只写不读；未显示时无需推动预览窗
		// （DragPreviewWindow.MoveWithCursor 自身也有 IsVisible 守卫，这里再早退一层）
		if (!IsShown) {
			return;
		}
		DragPreviewWindow.MoveWithCursor();
	}
}