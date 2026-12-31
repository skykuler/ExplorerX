using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExplorerX.Shell32;
using SharpSvgImage.Svg;
using static ExplorerX.Shell32.Shell32Interop;
using static ExplorerX.Win32.Win32Interop;

namespace ExplorerX.Utils;

internal static class IconHelper {
	public static DrawingImage FolderDrawingImage { get; }
	public static DrawingImage EmptyFolderDrawingImage { get; }
	public static DrawingImage UnknownFileDrawingImage { get; }
	public static BitmapImage ComputerBitmapImage { get; }

	/// <summary>
	/// 可以获取缩略图的文件格式
	/// </summary>
	private static readonly HashSet<string> ExtensionsWithThumbnail = new() {
		".lnk",
		".jpg",
		".jpeg",
		".png",
		".bmp",
		".tif",
		".tiff",
		".gif",
		".svg",
		".mp3",
		".flac",
		".avi",
		".wmv",
		".mpeg",
		".mp4",
		".m4v",
		".mov",
		".asf",
		".flv",
		".f4v",
		".rmvb",
		".rm",
		".3gp",
		".vob",
		".docx",
		".pptx",
		".pdf"
	};

	/// <summary>
	/// 如dll等文件，其图标都一样，就存拓展名下来，直接取，不用每次都生成
	/// </summary>
	private static readonly Dictionary<string, ImageSource> CachedIcons = new();
	private static readonly Dictionary<string, ImageSource> CachedLargeIcons = new();
	private static readonly Dictionary<string, ImageSource> CachedDriveIcons = new();

	/// <summary>
	/// v1.4.7（PF-016）：逐文件图标的 (路径 + 修改时间 + 大小) 有界缓存。
	/// .exe/.ico/.lnk 的图标嵌入在文件内部，此前完全不缓存：每次刷新/切换视图/重新进入目录
	/// 都要再走一遍 SHGetFileInfo + 唯一 STA 图标线程（串行）往返。
	/// 文件被替换（mtime/大小变化）或删除重建时缓存自然失效。
	/// </summary>
	private static readonly Dictionary<string, (DateTime LastWriteUtc, long Length, ImageSource Icon)> CachedFileLargeIcons = new(StringComparer.OrdinalIgnoreCase);
	private const int MaxFileIconCacheCount = 512;

	/// <summary>v1.4.7（PF-024）：SVG 图标/缩略图的 (路径 + 修改时间 + 大小) 有界缓存（解析+冻结成本高）</summary>
	private static readonly Dictionary<string, (DateTime LastWriteUtc, long Length, ImageSource Icon)> CachedSvgIcons = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// 图标缓存容量上限，防止长期浏览不同目录时缓存无限增长（超限清空，图标可重新生成）
	/// </summary>
	private const int MaxIconCacheCount = 10000;

	// ── B2 性能基线统计 ────────────────────────────────────────────
	// 小图标（详细信息视图）与缩略图（平铺/图标视图）两条路径的成本统计。
	// 小图标：SHGetFileInfo 同步调用；缩略图：IShellItemImageFactory COM 提取（每文件一次、无缓存）
	private static long smallIconCalls;
	private static long smallIconGenerates;
	private static long smallIconGenTicks;
	private static long thumbCalls;
	private static long thumbGenerates;
	private static long thumbGenTicks;

	/// <summary>
	/// 图标加载统计快照（B2 性能基线）：小图标与缩略图两条路径的调用数、实际生成数、均耗时。
	/// 与 Shell32Interop.IconStatsSnapshot（大图标队列）配合，覆盖全部三条图标路径。
	/// </summary>
	public static string IconLoadStatsSnapshot() {
		var siCalls = Interlocked.Read(ref smallIconCalls);
		var siGens = Interlocked.Read(ref smallIconGenerates);
		var siAvg = siGens > 0 ? Interlocked.Read(ref smallIconGenTicks) * 1000.0 / Stopwatch.Frequency / siGens : 0;
		var thCalls = Interlocked.Read(ref thumbCalls);
		var thGens = Interlocked.Read(ref thumbGenerates);
		var thAvg = thGens > 0 ? Interlocked.Read(ref thumbGenTicks) * 1000.0 / Stopwatch.Frequency / thGens : 0;
		return "小图标调用=" + siCalls + " 生成=" + siGens + " 均=" + siAvg.ToString("F2") + "ms"
			+ " | 缩略图调用=" + thCalls + " 提取=" + thGens + " 均=" + thAvg.ToString("F2") + "ms";
	}

	/// <summary>B2 基线：记录一次小图标实际生成（含耗时）</summary>
	private static void RecordSmallIconGenerate(long startTimestamp) {
		Interlocked.Increment(ref smallIconGenerates);
		Interlocked.Add(ref smallIconGenTicks, Stopwatch.GetTimestamp() - startTimestamp);
	}

	/// <summary>B2 基线：记录一次缩略图实际提取（含耗时）</summary>
	private static void RecordThumbGenerate(long startTimestamp) {
		Interlocked.Increment(ref thumbGenerates);
		Interlocked.Add(ref thumbGenTicks, Stopwatch.GetTimestamp() - startTimestamp);
	}

	static IconHelper() {
		var resources = Application.Current.Resources;
		FolderDrawingImage = (DrawingImage)resources["FolderDrawingImage"];
		EmptyFolderDrawingImage = (DrawingImage)resources["EmptyFolderDrawingImage"];
		UnknownFileDrawingImage = (DrawingImage)resources["UnknownFileDrawingImage"];
		// 用不带程序集名的相对 pack URI：与程序集名解耦（改名后无需同步修改，也不会因名称不一致而加载失败）
		var computerImage = new BitmapImage(new Uri("pack://application:,,,/Assets/Image/Computer.png"));
		// Freeze：图标会在后台线程被读取（列表图标异步加载），未冻结的 BitmapImage 跨线程访问会抛异常；
		// 本类的其它图标资源都是已冻结的共享资源，这里补齐
		computerImage.Freeze();
		ComputerBitmapImage = computerImage;
	}

	/// <summary>
	/// 空函数，目的只是为了确保在UI线程调用静态构造方法
	/// </summary>
	public static void Initialize() { }

	public static BitmapSource HIcon2BitmapSource(IntPtr hIcon) {
		var bitmap = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
		bitmap.Freeze();
		return bitmap;
	}

	public static BitmapSource HBitmap2BitmapSource(IntPtr hBitmap) {
		var bitmap = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
		bitmap.Freeze();
		return bitmap;
	}

	/// <summary>
	/// v1.2.26（用户反馈修复）：把"小内容 + 大透明边距"的图标规整为内容铺满的画布。
	///
	/// 问题现象：7-Zip 的 .rar/.7z 等文件，图标在**所有视图**下都缩在单元格左上角、明显小于其它文件。
	///
	/// 根因（源码级确认）：
	///   ① 系统映像列表（SHIL_Jumbo，256px）**不会放大小尺寸图标源**——第三方图标源
	///      （如 7-Zip 的 7z.dll，图标资源只有 16/32px）的小图标会被"贴"在 256px 画布**左上角**，
	///      其余区域是透明；而 Office 等提供 256px 的图标源（或走缩略图路径的 .docx/.pptx/.pdf）不受影响。
	///   ② 视图模板中的 Image 只设了 HorizontalAlignment/VerticalAlignment=Center、**没有显式尺寸**，
	///      而 WPF 的 Image 只在"图片大于可用空间"时缩小（MeasureOverride 返回 min(图片尺寸, 约束)），
	///      **永远不会放大** → 该位图整体被缩放后，实际可见内容只有画布的约 1/8，视觉上即"缩在角落的小图标"。
	///
	/// 处理：扫描 alpha 求内容边界框；若内容明显小于画布（任一边 &lt; 70%），
	/// 裁剪到边界框后按长边**等比放大回原画布尺寸** —— 之后显示端按常规缩小，视觉与其它图标一致。
	/// 正常图标（内容基本铺满）原样返回，零影响；结果按调用方的扩展名缓存复用，每个扩展名只算一次。
	/// </summary>
	private static BitmapSource NormalizeIconBounds(BitmapSource source) {
		try {
			var w = source.PixelWidth;
			var h = source.PixelHeight;
			// 只在带 alpha 的 32bpp 格式上检测；其它格式（如 Bgr32 无 alpha）无法判断内容边界，原样返回
			var format = source.Format;
			if (w <= 0 || h <= 0 || format != PixelFormats.Bgra32 && format != PixelFormats.Pbgra32) {
				return source;
			}
			var stride = w * 4;
			var pixels = new byte[stride * h];
			source.CopyPixels(pixels, stride, 0);
			int minX = w, minY = h, maxX = -1, maxY = -1;
			for (var y = 0; y < h; y++) {
				var rowOffset = y * stride;
				for (var x = 0; x < w; x++) {
					if (pixels[rowOffset + x * 4 + 3] > 8) {   // alpha 阈值：忽略极淡的抗锯齿边缘
						if (x < minX) {
							minX = x;
						}
						if (x > maxX) {
							maxX = x;
						}
						if (y < minY) {
							minY = y;
						}
						if (y > maxY) {
							maxY = y;
						}
					}
				}
			}
			if (maxX < minX || maxY < minY) {
				return source;   // 全透明（异常图标）：原样返回，交由显示端呈现空白
			}
			var contentW = maxX - minX + 1;
			var contentH = maxY - minY + 1;
			// 判定阈值（2026-10-16 用独立探针实测标定，实测数据）：
			//   异常图标（7-Zip .rar/.7z/.zip，图标源仅小尺寸）：256px 画布上内容仅 44x34 → 短边 13%
			//   正常图标（系统/Office/Pdf 等）：内容 167x224 ~ 199x222 → 短边 65% ~ 87%
			// 取 40% 作为分界：两边都有充足余量（13% ≪ 40% ≪ 65%），正常图标绝不被误剪
			if (contentW >= w * 0.4 && contentH >= h * 0.4) {
				return source;
			}
			var cropped = new CroppedBitmap(source, new Int32Rect(minX, minY, contentW, contentH));
			// 按长边等比放大回原画布尺寸（保持位图尺寸与正常图标一致，显示端无需任何配合改动）
			var scale = Math.Min((double)w / contentW, (double)h / contentH);
			var scaled = new TransformedBitmap(cropped, new ScaleTransform(scale, scale));
			scaled.Freeze();   // 图标会被后台线程/多标签并发读取，必须冻结
			return scaled;
		} catch (Exception e) {
			// 规整失败（异常像素格式/内存等）：退回原图，绝不因此让图标加载整体失败
			App.Log("[Icon] 图标内容规整失败，使用原图: " + e.Message);
			return source;
		}
	}

	public static ImageSource Svg2ImageSource(string svgPath) {
		// v1.4.7（PF-024）：先在当前线程（通常是后台图标线程）解析并尝试 Freeze——
		// 冻结后的 DrawingImage 可跨线程使用，无需把整段 SVG 解析搬回 UI 线程（大 SVG 会卡 UI）。
		// 若产物不可冻结（CanFreeze=false 或 Freeze 抛异常），退回原路径回 UI 线程创建。
		try {
			var svg = new SvgRender();
			var image = new DrawingImage(svg.LoadDrawing(svgPath));
			if (image.CanFreeze) {
				image.Freeze();
				return image;
			}
		} catch (Exception e) {
			Debug.WriteLine("[Icon] 后台解析 SVG 失败，回退 UI 线程: " + e.Message);
		}
		return Application.Current.Dispatcher.Invoke(() => {
			var svg = new SvgRender();
			return new DrawingImage(svg.LoadDrawing(svgPath));
		});
	}

	/// <summary>
	/// v1.4.7（PF-024）：带 (路径 + mtime + 大小) 缓存的 SVG 图标/缩略图获取。
	/// </summary>
	private static ImageSource GetSvgImageCached(string svgPath) {
		var hasStamp = false;
		var stamp = default(DateTime);
		var length = 0L;
		try {
			var info = new FileInfo(svgPath);
			if (info.Exists) {
				stamp = info.LastWriteTimeUtc;
				length = info.Length;
				hasStamp = true;
				lock (CachedSvgIcons) {
					if (CachedSvgIcons.TryGetValue(svgPath, out var entry)
						&& entry.LastWriteUtc == stamp && entry.Length == length) {
						return entry.Icon;
					}
				}
			}
		} catch {
			// 文件信息不可读：按无缓存处理
		}
		var icon = Svg2ImageSource(svgPath);
		if (hasStamp) {
			lock (CachedSvgIcons) {
				if (CachedSvgIcons.Count >= MaxFileIconCacheCount) {
					CachedSvgIcons.Clear();
				}
				CachedSvgIcons[svgPath] = (stamp, length, icon);
			}
		}
		return icon;
	}

	/// <summary>
	/// 获取文件的小图标
	/// </summary>
	/// <param name="path">文件路径</param>
	/// <param name="useFileAttr">如果为false，那就去找文件本身并生成缩略图（比如exe这种）；如果为true，那就只根据拓展名生成缩略图</param>
	/// <returns></returns>
	public static ImageSource GetSmallIcon(string path, bool useFileAttr) {
		Interlocked.Increment(ref smallIconCalls);   // B2 基线
		var extension = Path.GetExtension(path);
		if (string.IsNullOrEmpty(extension)) {
			return UnknownFileDrawingImage;
		}
		extension = extension.ToLowerInvariant();
		var isLnk = extension == ".lnk";
		var useCache = extension is not ".exe" and not ".ico" && !isLnk;
		if (useCache) {
			lock (CachedIcons) {
				if (CachedIcons.TryGetValue(extension, out var icon)) {
					return icon;
				}
			}
		}

		if (extension == ".svg") {
			return GetSvgImageCached(path);
		}

		var dwFa = useFileAttr ? FileAttribute.Normal : 0;
		var flags = SHGFI.Icon | SHGFI.LargeIcon;
		if (useFileAttr) {
			flags |= SHGFI.UseFileAttributes;
		} else if (isLnk) {
			flags |= SHGFI.LinkOverlay;
		}

		// B2 基线：实际生成段计时（SHGetFileInfo 同步调用——详细信息视图的主成本路径）
		var genStart = Stopwatch.GetTimestamp();
		var shFileInfo = new ShFileInfo();
		var res = SHGetFileInfo(path, dwFa, ref shFileInfo, Marshal.SizeOf(shFileInfo), flags);
		// 返回 DWORD_PTR：失败时为 0（非负数），判断必须用 == IntPtr.Zero
		if (res == IntPtr.Zero || shFileInfo.hIcon == IntPtr.Zero) {
			RecordSmallIconGenerate(genStart);
#if DEBUG
			Trace.WriteLine($"无法获取 {path} 的图标，Res: {res}");
#endif
			return UnknownFileDrawingImage;
		}

		// v1.3.1（P1-10 修复）：图标转换是每文件一次的热路径；若转换中途抛异常而未释放，
		// 会持续泄漏 HICON（系统上限约 1 万个），最终全程序图标加载失败。
		ImageSource result;
		try {
			result = NormalizeIconBounds(HIcon2BitmapSource(shFileInfo.hIcon));
		} finally {
			DestroyIcon(shFileInfo.hIcon);
		}
		RecordSmallIconGenerate(genStart);

		if (useCache) {
			lock (CachedIcons) {
				if (CachedIcons.Count >= MaxIconCacheCount) {
					CachedIcons.Clear();
				}
				CachedIcons[extension] = result;
			}
		}
		return result;
	}

	/// <summary>
	/// 获取文件的大图标
	/// </summary>
	/// <param name="path">文件路径</param>
	/// <param name="useFileAttr">如果为false，那就去找文件本身并生成缩略图（比如exe这种）；如果为true，那就只根据拓展名生成缩略图</param>
	/// <returns></returns>
	public static ImageSource GetLargeIcon(string path, bool useFileAttr) {
		var extension = Path.GetExtension(path);
		if (path.Length != 3 && string.IsNullOrEmpty(extension)) {
			return UnknownFileDrawingImage;
		}
		extension = extension.ToLowerInvariant();
		// 缓存策略与 GetSmallIcon 对齐：图标由扩展名决定的类型按扩展名缓存；
		// .exe/.ico/.lnk 的图标嵌入在文件内部，必须逐文件获取。
		// 这是图标/缩略图视图下打开大目录的关键性能路径（每条无缓存请求约 5ms+）
		var useCache = path.Length != 3 && extension is not ".exe" and not ".ico" and not ".lnk";
		if (useCache) {
			lock (CachedLargeIcons) {
				if (CachedLargeIcons.TryGetValue(extension, out var icon)) {
					return icon;
				}
			}
		}

		// v1.4.7（PF-016）：.exe/.ico/.lnk 逐文件图标改走 (路径+mtime+大小) 有界缓存——
		// 同一文件在刷新/切视图/重进目录时不再重复排队等唯一 STA 图标线程。
		var useFileCache = !useCache && path.Length != 3;
		var fileStamp = default(DateTime);
		var fileLength = 0L;
		if (useFileCache) {
			try {
				var info = new FileInfo(path);
				if (info.Exists) {
					fileStamp = info.LastWriteTimeUtc;
					fileLength = info.Length;
					lock (CachedFileLargeIcons) {
						if (CachedFileLargeIcons.TryGetValue(path, out var entry)
							&& entry.LastWriteUtc == fileStamp && entry.Length == fileLength) {
							return entry.Icon;
						}
					}
				}
			} catch {
				// 文件信息不可读：按无缓存处理
			}
		}
		
		var dwFa = useFileAttr ? FileAttribute.Normal : 0;
		var flags = SHGFI.SysIconIndex;
		if (useFileAttr) {
			flags |= SHGFI.UseFileAttributes;
		} else if (extension == ".lnk") {
			flags |= SHGFI.LinkOverlay;
		}

		var shFileInfo = new ShFileInfo();
		
		// SHGetFileInfo 现在返回 DWORD_PTR：失败为 0，判断用 == IntPtr.Zero
		var shellInfoResult = SHGetFileInfo(path, dwFa, ref shFileInfo, Marshal.SizeOf(shFileInfo), flags);
		if (shellInfoResult == IntPtr.Zero) {
			return UnknownFileDrawingImage;
		}

		var iconIndex = shFileInfo.iIcon;
		var hIcon = IntPtr.Zero;
		var hr = Shell32Interop.GetLargeIcon(iconIndex, ILD.Transparent, ref hIcon);
		if (hr != 0 || hIcon == IntPtr.Zero) {
#if DEBUG
			Trace.WriteLine(Marshal.GetExceptionForHR(hr)!.Message);
#endif
			return UnknownFileDrawingImage;
		}

		// v1.3.1（P1-10 修复）：同上，转换失败也必须释放 HICON
		ImageSource bs;
		try {
			bs = NormalizeIconBounds(HIcon2BitmapSource(hIcon));
		} finally {
			DestroyIcon(hIcon);
		}

		if (useCache) {
			lock (CachedLargeIcons) {
				if (CachedLargeIcons.Count >= MaxIconCacheCount) {
					CachedLargeIcons.Clear();
				}
				CachedLargeIcons[extension] = bs;
			}
		} else if (useFileCache && fileStamp != default) {
			lock (CachedFileLargeIcons) {
				if (CachedFileLargeIcons.Count >= MaxFileIconCacheCount) {
					CachedFileLargeIcons.Clear();
				}
				CachedFileLargeIcons[path] = (fileStamp, fileLength, bs);
			}
		}
		return bs;
	}

	public static ImageSource GetDriveThumbnail(string name) {
		if (!Directory.Exists(name)) {
			return UnknownFileDrawingImage;
		}
		lock (CachedDriveIcons) {
			if (CachedDriveIcons.TryGetValue(name, out var cache)) {
				return cache;
			}
		}
		var icon = GetLargeIcon(name, true);
		lock (CachedDriveIcons) {
			if (CachedDriveIcons.Count >= MaxIconCacheCount) {
				CachedDriveIcons.Clear();
			}
			CachedDriveIcons[name] = icon;
		}
		return icon;
	}

	/// <summary>
	/// 获取文件的缩略图，如果文件没有缩略图，就获取高清图标
	/// </summary>
	/// <param name="path"></param>
	/// <returns></returns>
	/// <exception cref="FileNotFoundException"></exception>
	/// <exception cref="Exception"></exception>
	public static ImageSource GetPathThumbnail(string path) {
		Interlocked.Increment(ref thumbCalls);   // B2 基线
		var extension = Path.GetExtension(path);
		if (string.IsNullOrEmpty(extension)) {
			return UnknownFileDrawingImage;
		}
		extension = extension.ToLowerInvariant();
		if (ExtensionsWithThumbnail.Contains(extension)) {
			if (extension == ".svg") {
				return GetSvgImageCached(path);
			}
			// B2 基线：缩略图提取段计时（COM 提取，每文件一次且无缓存——平铺/图标视图的主成本路径）
			var thumbStart = Stopwatch.GetTimestamp();
			var retCode = SHCreateItemFromParsingName(path, null, GUID_IShellItem2, out var nativeShellItem);
			if (retCode != 0) {
				RecordThumbGenerate(thumbStart);   // 失败同样是真实成本
				// 发生错误，fallback to加载大图标
#if DEBUG
				Trace.WriteLine($"加载缩略图出错：{path} fallback to GetLargeIcon");
#endif
				return GetLargeIcon(path, false);
			}
			var size = new SizeW {
				width = 128,
				height = 128
			};
			// GetImage 抛异常（路径失效/COM 错误）时也必须释放 COM 对象：
			// 原实现只在成功路径 Release，异常路径会泄漏 shell item
			var hr = 0;
			var hBitmap = IntPtr.Zero;
			try {
				hr = ((IShellItemImageFactory)nativeShellItem).GetImage(size, ThumbnailOptions.ThumbnailOnly, out hBitmap);
			} finally {
				Marshal.ReleaseComObject(nativeShellItem);
			}
			RecordThumbGenerate(thumbStart);
			if (hr != 0 || hBitmap == IntPtr.Zero) {
				// 发生错误，fallback to加载大图标
#if DEBUG
				Trace.WriteLine($"加载缩略图出错：{path} fallback to GetLargeIcon");
#endif
				return GetLargeIcon(path, false);
			}
			// v1.3.1（P1-10 修复）：缩略图位图同样必须在异常路径释放（HBITMAP 属 GDI 资源）
			ImageSource thumbImage;
			try {
				thumbImage = HBitmap2BitmapSource(hBitmap);
			} finally {
				DeleteObject(hBitmap);
			}
			return thumbImage;
		}
		return GetLargeIcon(path, false);
	}
}