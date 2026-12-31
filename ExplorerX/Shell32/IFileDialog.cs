using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ExplorerX.Shell32;

// 所有返回 uint（HRESULT）的方法补 [PreserveSig]：原声明返回 uint 却未标注该特性时，
// CLR 会按"HRESULT 转异常"处理——失败时抛出 COMException，不把错误码返回给调用方；
// 而调用方（OpenFolderDialog）是按返回值判断成败的（"Show(...) == 0"、"GetResult(...) == 0"），
// 不标注时该判断的语义不可靠（如用户取消对话框这类预期内的"非 S_OK"会变成异常）。
// 加标注后各方法原样返回 HRESULT（S_OK=0、失败/取消为其它值），调用方按值分支即可。
// 例外：SetDefaultFolder 原生返回 void（无 retval），保持"失败抛异常"风格，故意不加。
[ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileDialog {
	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint Show([In, Optional] IntPtr hwndOwner); //IModalWindow 


	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetFileTypes([In] uint cFileTypes, [In, MarshalAs(UnmanagedType.LPArray)] IntPtr rgFilterSpec);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetFileTypeIndex([In] uint iFileType);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint GetFileTypeIndex(out uint piFileType);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint Advise([In, MarshalAs(UnmanagedType.Interface)] IntPtr pfde, out uint pdwCookie);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint Unadvise([In] uint dwCookie);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetOptions([In] FOS fos);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint GetOptions(out FOS fos);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	void SetDefaultFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint GetFolder([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint GetCurrentSelection([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint GetResult([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint AddPlace([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint fdap);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint Close([MarshalAs(UnmanagedType.Error)] uint hr);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetClientGuid([In] ref Guid guid);

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint ClearClientData();

	[MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
	[PreserveSig]
	uint SetFilter([MarshalAs(UnmanagedType.Interface)] IntPtr pFilter);
}