using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows;
using ExplorerX.Views.Controls;
using HarmonyLib;

namespace ExplorerX.Win32;

public enum DataObjectType {
	Unknown, FileDrop, Bitmap, Text, UnicodeText, Html
}

/// <summary>
/// 解析一个DataObject的数据类型
/// </summary>
public class DataObjectContent {
	/// <summary>
	/// 当剪切板变化时触发，数据会放在<see cref="Clipboard"/>中
	/// </summary>
	public static event Action? ClipboardChanged;

	public static DataObjectContent Clipboard { get; private set; }

	/// <summary>
	/// 当外部拖放进来的时候，会解析并存放在这里
	/// </summary>
	public static DataObjectContent? Drag { get; private set; }

	public DataObjectType Type { get; }

	public object? Data { get; }

	private static readonly DataObjectContent Default;

	private static readonly Dictionary<string, DataObjectType> TypePairs = new() {
		{ DataFormats.FileDrop, DataObjectType.FileDrop },
        { DataFormats.Bitmap, DataObjectType.Bitmap },
        { DataFormats.Text, DataObjectType.Text },
        { DataFormats.UnicodeText, DataObjectType.UnicodeText },
        { DataFormats.Html, DataObjectType.Html }
	};

	static DataObjectContent() {
		// v1.4.7（F-002）：先完成 Clipboard/Default 初始化——无论后面 Harmony 反射 patch 成败，
		// 静态构造都必须能正常完成。原实现把赋值排在 patch 之后且无异常隔离：
		// WPF 内部类型/方法名一变（GetType/GetMethod 返回 null）即抛 TypeInitializationException，
		// 类型被永久毒化（之后每次访问都抛）→ 新建标签页/窗口直接崩溃、剪贴板与拖放全灭。
		Clipboard = Default = new DataObjectContent(null, DataObjectType.Unknown);
		// v1.4.7 返工（.NET 9 兼容）：Harmony 的补丁共享状态（HarmonySharedState.UpdatePatchInfo →
		// PatchInfoSerialization.Serialize）依赖 BinaryFormatter，而 .NET 9 运行时已彻底移除
		// BinaryFormatter（任何兼容开关均失效）→ 所有版本 Harmony 在 .NET 9 上 Patch 必然
		// PlatformNotSupportedException（实测 2.3.3 LocalBuilder 抽象类 / 2.3.6、2.4.3、3.0.0-rc.11
		// BinaryFormatter 已移除）。.NET 9+ 不再尝试补丁，改走 MainWindow/FileListView 的内置降级拖放路径。
		if (Environment.Version.Major >= 9) {
			App.Log("[Startup] 窗口拖放：.NET 9+ 运行时不支持 Harmony 反射补丁，启用内置降级拖放路径");
			return;
		}
		// patch 属于"锦上添花"的反射副作用：失败只记日志降级（IsWindowDragEnter/Leave 恒 false；
		// .NET 8 上正常生效；若失败 MainWindow/FileListView 同样会走内置降级拖放路径）
		try {
			var harmony = new Harmony("ExplorerXDragDropPatch");
			var type = typeof(DragDrop).Assembly.GetType("System.Windows.OleDropTarget");
			if (type == null) {
				App.Log("[DragDrop] 未找到 System.Windows.OleDropTarget，窗口拖放状态补丁跳过（已降级）");
				return;
			}
			var dragEnter = type.GetMethod("MS.Win32.UnsafeNativeMethods.IOleDropTarget.OleDragEnter", BindingFlags.Instance | BindingFlags.NonPublic);
			var dragLeave = type.GetMethod("MS.Win32.UnsafeNativeMethods.IOleDropTarget.OleDragLeave", BindingFlags.Instance | BindingFlags.NonPublic);
			if (dragEnter == null || dragLeave == null) {
				App.Log("[DragDrop] 未找到 OleDragEnter/OleDragLeave 方法，窗口拖放状态补丁跳过（已降级）");
				return;
			}
			harmony.Patch(dragEnter,
				new HarmonyMethod(typeof(DataObjectContent).GetMethod("OleDragEnterPrefix", BindingFlags.Static | BindingFlags.NonPublic)),
				new HarmonyMethod(typeof(DataObjectContent).GetMethod("OleDragEnterPostfix", BindingFlags.Static | BindingFlags.NonPublic)));
			harmony.Patch(dragLeave,
				new HarmonyMethod(typeof(DataObjectContent).GetMethod("OleDragLeavePrefix", BindingFlags.Static | BindingFlags.NonPublic)),
				new HarmonyMethod(typeof(DataObjectContent).GetMethod("OleDragLeavePostfix", BindingFlags.Static | BindingFlags.NonPublic)));
			DragDropPatchAvailable = true;   // v1.4.7 返工：两个补丁均成功才算可用
		} catch (Exception e) {
			// 任何反射/补丁异常都不得逃逸出静态构造（否则类型永久不可用）
			App.Log("[DragDrop] 窗口拖放状态补丁失败（已降级）: " + e);
		}
	}

	private DataObjectContent(object? data, DataObjectType type) {
		Data = data;
		Type = type;
	}

	/// <summary>
	/// 解析，如果是支持的格式
	/// </summary>
	/// <param name="iDataObject"></param>
	/// <returns></returns>
	public static DataObjectContent Parse(IDataObject? iDataObject) {
		// v1.2.29（用户反馈修复：在 A 文件夹复制后，到 B 文件夹无法粘贴）：
		// 原判定 `iDataObject is DataObject` 是对**具体实现类**的硬判断，而
		// Clipboard.GetDataObject() 返回的是 OLE/COM 包装对象，**不保证**具体类型是 System.Windows.DataObject
		// → 类型不符时直接返回 Default（Type=Unknown）→ CanPaste 恒为 false：
		//   粘贴按钮置灰、右键无粘贴项、粘贴逻辑被静默跳过（用户感知为"无法粘贴"）。
		// 改为按 IDataObject **接口能力**判断（GetDataPresent + GetData），任何实现均可正确解析。
		if (iDataObject == null) {
			return Default;
		}
		foreach (var (key, type) in TypePairs) {
			try {
				if (!iDataObject.GetDataPresent(key)) {
					continue;
				}
				var data = iDataObject.GetData(key);
				if (data != null) {
					return new DataObjectContent(data, type); // 拿到第一种就停止
				}
			} catch {
				// 个别格式在取数据时会抛异常（属正常情况，见 stackoverflow.com/a/34092811/6116637）：
				// 跳过该格式继续尝试下一个——避免单个格式异常把整个剪贴板判成 Unknown
				continue;
			}
		}
		return Default;
	}

	/// <summary>
	/// 读取当前剪贴板内容。剪贴板可能被其它进程短时占用（COMException: CLIPBRD_E_CANT_OPEN），
	/// 此时重试若干次；仍失败则保留上一次的内容，等待下一次剪贴板通知。
	/// 注意：本方法会从窗口消息回调（WM_DRAWCLIPBOARD）中被调用，异常若逃逸将导致整个进程崩溃，
	/// 因此必须在此吞掉异常。
	/// </summary>
	public static void HandleClipboardChanged() {
		for (var attempt = 0; attempt < 2; attempt++) {
			var parsed = false;
			try {
				Clipboard = Parse(System.Windows.Clipboard.GetDataObject());
				parsed = true;
			} catch (System.Runtime.InteropServices.COMException) {
				Thread.Sleep(20);  // 剪贴板被其它进程占用，稍后重试
			} catch {
				return;  // 其它异常：保留上一次内容
			}
			if (!parsed) {
				continue;
			}
			// v1.3.5（P2 修复）：事件**移出 try** —— 原先任一订阅者抛异常会被当成
			// "剪贴板读取失败"吞掉，后续订阅者收不到通知（语义错位）。
			// v1.4.7（PF-036）：按 GetInvocationList 逐个调用并隔离异常——与注释承诺的"逐个隔离"一致
			// （原实现虽移出 try 但仍单次 Invoke：第一个订阅者抛异常后，后续订阅者收不到通知）
			var handlers = ClipboardChanged?.GetInvocationList();
			if (handlers != null) {
				foreach (var handler in handlers) {
					try {
						((Action)handler).Invoke();
					} catch (Exception ex) {
						App.Log("[Clipboard] ClipboardChanged 订阅者异常（已隔离）: " + ex.Message);
					}
				}
			}
			return;
		}
		// 重试仍失败：放弃本次更新（WPF 的 Clipboard 内部已含重试），下一次剪贴板变化通知仍会尝试
	}

	public static void HandleDragEnter(DragEventArgs e) {
		Drag = Parse(e.Data);
		// v1.4.7 返工：记录拖入解析结果与所走路径（Harmony 补丁 / .NET 9+ 内置降级），便于实机排障
		App.Log("[DragDrop] 窗口拖入（" + (DragDropPatchAvailable ? "Harmony 补丁" : "内置降级路径") + "）类型=" + Drag.Type);
		if (Drag.Type == DataObjectType.FileDrop && Drag.Data is string[] { Length: > 0 } filePaths) {
			DragFilesPreview.Singleton.SetFilePaths(filePaths);
			DragFilesPreview.ShowPreview();
		}
	}

	public static void HandleDragLeave() {
		if (DragFilesPreview.IsInternalDrag) {
			return;
		}
		Drag = null;
		DragFilesPreview.HidePreview();
	}

	#region Patch

	/// <summary>
	/// v1.4.7 返工（.NET 9 兼容）：窗口拖放 Harmony 补丁是否真正打上（仅 .NET 8 及以下会尝试）。
	/// 为 false 时 MainWindow 的 PreviewDrag*/PreviewDrop 与 FileListView.OnDragLeave 走内置降级路径：
	/// 以"Drag 为空"判首次进入窗口、以延迟一拍的活动号判定真正离开窗口，不再依赖 OleDragEnter/Leave 钩子。
	/// </summary>
	public static bool DragDropPatchAvailable { get; private set; }

	public static bool IsWindowDragEnter { get; private set; }

	public static bool IsWindowDragLeave { get; private set; }

	// ReSharper disable UnusedMember.Local
#pragma warning disable IDE0051 // 删除未使用的私有成员
	private static void OleDragEnterPrefix() {
		IsWindowDragEnter = true;
	}

	private static void OleDragEnterPostfix() {
		IsWindowDragEnter = false;
	}

	private static void OleDragLeavePrefix() {
		IsWindowDragLeave = true;
	}

	private static void OleDragLeavePostfix() {
		IsWindowDragLeave = false;
	}
#pragma warning restore IDE0051 // 删除未使用的私有成员
	// ReSharper restore UnusedMember.Local

	#endregion
}