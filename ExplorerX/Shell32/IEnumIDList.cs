using System;
using System.Runtime.InteropServices;

namespace ExplorerX.Shell32; 

/// <summary>
/// 枚举 shell 文件夹中的 ITEMIDLIST。
/// 所有方法补 [PreserveSig]：原声明返回 uint 却未标 PreserveSig，
/// CLR 会按"HRESULT 转异常"处理——失败时抛出 COMException 而不是把错误码返回给调用方；
/// 而枚举调用方正是用 Next 的返回值判断 S_FALSE（枚举结束），
/// 不加 PreserveSig 时该判断的语义不可靠。加标注后 HRESULT 原样返回：
/// S_OK(0)=取到元素、S_FALSE(1)=枚举结束、负值=失败，调用方按值分支处理即可。
/// 返回类型保持 uint（与 int 同为 32 位，位模式一致），不改动调用方代码
/// </summary>
[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("000214F2-0000-0000-C000-000000000046")]
public interface IEnumIDList {
	/// <summary>
	/// Retrieves the specified number of item identifiers in the
	/// enumeration sequence and advances the current position by
	/// the number of items retrieved.
	/// </summary>
	/// <param name="celt">Number of elements in the array pointed to by the rgelt parameter.</param>
	/// <param name="rgelt">
	/// Address of an array of ITEMIDLIST pointers that receives the item identifiers. The implementation must allocate these item identifiers
	/// using the Shell's allocator (retrieved by the SHGetMalloc function). The calling application is responsible for freeing the item
	/// identifiers using the Shell's allocator.
	/// </param>
	/// <param name="pceltFetched">
	/// Address of a value that receives a count of the item identifiers actually returned in rgelt. The count can be smaller than the value
	/// specified in the celt parameter. This parameter can be NULL only if celt is one.
	/// </param>
	/// <remarks>pceltFetched 原生是 ULONG*（32 位）；原声明为 ref IntPtr（64 位）会让 API
	/// 只写 4 字节，读取到的计数高位为残留垃圾值</remarks>
	[PreserveSig]
	uint Next(uint celt, ref IntPtr rgelt, ref uint pceltFetched);

	/// <summary>
	/// Skips over the specified number of elements in the enumeration sequence.
	/// </summary>
	/// <param name="celt">Number of item identifiers to skip.</param>
	[PreserveSig]
	uint Skip(uint celt);

	/// <summary>
	/// Returns to the beginning of the enumeration sequence.
	/// </summary>
	[PreserveSig]
	uint Reset();

	/// <summary>
	/// Creates a new item enumeration object with the same contents and state as the current one.
	/// </summary>
	/// <param name="ppenum">
	/// Address of a pointer to the new enumeration object. The calling application must
	/// eventually free the new object by calling its Release member function.
	/// </param>
	[PreserveSig]
	uint Clone(out IEnumIDList ppenum);
}