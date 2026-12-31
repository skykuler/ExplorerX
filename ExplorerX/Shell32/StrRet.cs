using System;
using System.Runtime.InteropServices;

namespace ExplorerX.Shell32; 

/// <summary>
/// Contains strings returned from the IShellFolder interface methods.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 272)]
public struct StrRet {
	/// <summary>
	/// A value that specifies the desired format of the string. This can be one of the following values.
	/// </summary>
	public enum Type {
		/// <summary>
		/// The string is at the address specified by pOleStr member.
		/// </summary>
		WStr = 0x0000,

		/// <summary>
		/// The uOffset member value indicates the number of bytes from the beginning of the item identifier list where the string is located.
		/// </summary>
		Offset = 0x0001,

		/// <summary>
		/// The string is returned in the cStr member.
		/// </summary>
		CStr = 0x0002
	}

	/// <summary>
	/// A value that specifies the desired format of the string.
	/// </summary>
	public Type uType;

	/// <summary>
	/// The string data.
	/// </summary>
	public IntPtr data;

	public override string? ToString() {
		if (data == IntPtr.Zero) {
			return null;
		}
		switch (uType) {
		case Type.WStr: {
			// STRRET_WSTR 的字符串由 shell（COM 任务分配器）分配，调用方读取后必须释放，
			// 否则每个名称泄漏一次（目录逐项读取场景下泄漏量持续累积）
			var result = Marshal.PtrToStringUni(data);
			try {
				Marshal.FreeCoTaskMem(data);
			} catch {
				// 释放失败不影响返回值
			}
			data = IntPtr.Zero;
			return result;
		}
		case Type.CStr:
			// v1.4.7（F-012）：STRRET_CSTR 的字符串是紧随 uType 的内联 char[260]（不是指针），
			// 本结构体把联合体前 8 字节映射为 IntPtr data → 直接 PtrToStringAnsi(data) 会把字符串
			// 前 8 个字符当作指针解引用（AV）。当前零调用方的预留代码：不再保留错误实现，
			// 需要 CStr 支持时须用 Marshal.OffsetOf<StrRet>(nameof(data)) 取内联地址。
			return null;
		default:
			// Offset 形式（相对于 PIDL 的偏移）：本结构体不携带 PIDL 上下文，无法解析。
			// 原先抛异常会中断整行属性解析，改为返回 null 让调用方跳过该列。
			return null;
		}
	}
}