using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExplorerX.Utils;

namespace ExplorerX.Views.Controls;

public partial class ImagePreviewPopup {
	public static ImagePreviewPopup Instance { get; } = new();

	static ImagePreviewPopup() { }

	private ImagePreviewPopup() {
		InitializeComponent();
	}

	/// <summary>v1.4.7（PF-023）：加载代次号——Close/新 Load 递增，在途解码结果代次不符即丢弃</summary>
	private int loadGeneration;

	public override async void Load(string filePath) {
		var generation = ++loadGeneration;
		if (!File.Exists(filePath)) {
			return;
		}
		// Load 由 100ms 悬停 timer 回调调用，损坏图片/非法文件名会抛异常——隔离避免崩应用
		try {
			FilePath = filePath;
			// v1.2.9 B4B-07：每次 Load 开头重置状态文字（成功路径也重置）——
			// 原实现只在失败路径写 StatusTextBlock，上一次失败留下的"无法预览"文字
			// 会在下一次成功加载后继续残留在图片上方
			StatusTextBlock.Text = string.Empty;
			// v1.2.9 V129-12：扩展名为文件名场景，大小写转换用文化无关版本（tr-TR 下 "I"→"ı" 会匹配失败）
			var extension = Path.GetExtension(filePath).ToLowerInvariant();
			var isGif = extension == ".gif";
			// v1.4.7（PF-023）：读盘+解码放后台线程（产物 Freeze 后可跨线程），
			// 完成后校验代次再回填——快速移动鼠标/关闭弹窗时不会串图或残留旧图
			var image = await Task.Run(() => {
				try {
					return extension switch {
						// v1.2.9 B4B-04：GIF 从文件流构造 BitmapImage 静态首帧（绕开 HandyControl
						// GifImage 对绝对 URI 的不支持路径）
						".gif" => (ImageSource)LoadStaticGifFrame(filePath),
						".svg" => IconHelper.Svg2ImageSource(filePath),
						_ => LoadBitmapImage(filePath)
					};
				} catch (Exception e) {
					App.Log("[Preview] 图片预览失败: " + filePath + " - " + e.Message);
					return (ImageSource?)null;
				}
			});
			if (generation != loadGeneration) {
				return;  // 已被新的 Load / Close 取代
			}
			if (image == null) {
				// 解码失败（损坏/权限）：弹窗仍然打开并显示状态文字，避免"悬停后什么都没出现"
				ShowPreviewFailed();
				return;
			}
			if (isGif) {
				// 同时 Dispose 旧 GifImage：释放其内部 GDI+ 句柄（NativeImage 被覆盖时不释放的泄漏点）
				GifImage.Dispose();
			}
			GifImage.Visibility = Visibility.Collapsed;
			Image.Source = image;
			Image.Visibility = Visibility.Visible;
			IsOpen = true;
		} catch (Exception ex) {
			if (generation != loadGeneration) {
				return;
			}
			App.Log("[Preview] 图片预览失败: " + filePath + " - " + ex.Message);
			ShowPreviewFailed();
		}
	}

	/// <summary>v1.4.7（PF-023）：解码失败时显示"无法预览"状态文字</summary>
	private void ShowPreviewFailed() {
		try {
			GifImage.Visibility = Visibility.Collapsed;
			Image.Visibility = Visibility.Collapsed;
			StatusTextBlock.Text = "NoPreviewAvailable".L();
			IsOpen = true;
		} catch {
			// 连提示都显示不了（弹窗已释放等）：保持关闭即可
		}
	}

	/// <summary>v1.4.7（PF-023）：从文件解码 BitmapImage（后台线程调用，Freeze 后可跨线程赋值）</summary>
	private static BitmapImage LoadBitmapImage(string filePath) {
		var bitmap = new BitmapImage();
		bitmap.BeginInit();
		bitmap.CacheOption = BitmapCacheOption.OnLoad;
		bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
		bitmap.DecodePixelWidth = 1920;  // 超大图（全景/卫星图）限制解码尺寸，防内存峰值
		bitmap.EndInit();
		bitmap.Freeze();
		return bitmap;
	}

	/// <summary>
	/// 从文件流加载 GIF 首帧为静态 BitmapImage（v1.2.9 B4B-04）。
	/// 用 StreamSource 而非 UriSource：BitmapImage 对本地文件本就支持流式读取，
	/// 绕开 GifImage 对"绝对 URI"不支持的加载链。OnLoad 使流在 EndInit 时读毕，
	/// 可在 using 结束时安全关闭文件句柄（避免占用被预览的文件）
	/// </summary>
	private static BitmapImage LoadStaticGifFrame(string filePath) {
		var bitmap = new BitmapImage();
		bitmap.BeginInit();
		bitmap.CacheOption = BitmapCacheOption.OnLoad;
		using (var stream = File.OpenRead(filePath)) {
			bitmap.StreamSource = stream;
			bitmap.DecodePixelWidth = 1920;
			bitmap.EndInit();
		}
		bitmap.Freeze();
		return bitmap;
	}

	public override void Close() {
		loadGeneration++;   // v1.4.7（PF-023）：作废在途异步解码
		IsOpen = false;
		Image.Source = null;
		Image.Visibility = Visibility.Collapsed;
		// v1.2.9 B4B-04：Dispose 释放 GifImage 内部 GDI+ 句柄（NativeImage）；
		// 原实现只置 Uri=null 不清句柄，句柄泄漏到控件 Unloaded/终结器才回收
		GifImage.Uri = null;
		GifImage.Dispose();
		GifImage.Visibility = Visibility.Collapsed;
		FilePath = null;
	}

	public override void HandleMouseScroll(MouseWheelEventArgs e) { }
}