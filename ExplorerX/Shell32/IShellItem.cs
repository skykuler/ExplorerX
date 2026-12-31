using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ExplorerX.Shell32; 

// 跨套间调用说明：
// IShellItem / IShellItemArray 由 shell 实现，通常支持跨套间使用（free-threaded 封送/聚合 FTM），
// 从后台 MTA 线程调用一般可行；但通过 IShellFolder 获得的接口（含各命名空间扩展）其单元模型
// 取决于实现方，在 STA 线程创建后长期缓存到工作线程使用存在封送失败（E_NOINTERFACE）的风险。
// 建议：这类对象只做短暂使用并及时 Release，不要跨线程长期缓存。
// IShellItem 各方法已补 [PreserveSig]：原声明返回 int 却未标注，CLR 会按"HRESULT 转异常"处理——
// 失败时抛 COMException，不把错误码返回给调用方；而调用方是按返回值判断成败的
// （如 OpenFolderDialog 用 "GetDisplayName(...) == 0" 判断），不标注时该判断的语义不可靠。
// 加标注后 HRESULT 原样返回（S_OK=0，失败为负值），调用方自行按值分支。
// 注：IShellItemArray 的 void 方法保持"失败抛异常"风格（原生无 retval，故意不加）

[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid(Shell32Interop.IID_IShellItem)]
internal interface IShellItem {
	[PreserveSig]
	int BindToHandler(IBindCtx? pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
	[PreserveSig]
	int GetParent(out IShellItem ppsi);
	[PreserveSig]
	int GetDisplayName(SIGDN sigdnName, out IntPtr ppszName);
	[PreserveSig]
	int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
	[PreserveSig]
	int Compare(IShellItem psi, uint hint, out int piOrder);
}

[ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemArray {
    // Not supported: IBindCtx
    [MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
    void BindToHandler([In] IntPtr pbc, [In] ref Guid rbhid, [In] ref Guid riid, out IntPtr ppvOut);

    [MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
    void GetPropertyStore([In] int Flags, [In] ref Guid riid, out IntPtr ppv);

    [MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
    void GetPropertyDescriptionList([In] IntPtr keyType, [In] ref Guid riid, out IntPtr ppv);

    [MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
    void GetAttributes([In] IntPtr dwAttribFlags, [In] uint sfgaoMask, out uint psfgaoAttribs);

    [MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
    void GetCount(out uint pdwNumItems);

    [MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
    void GetItemAt([In] uint dwIndex, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);

    // Not supported: IEnumShellItems (will use GetCount and GetItemAt instead)
    [Obsolete, MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
    void EnumItems([MarshalAs(UnmanagedType.Interface)] out IntPtr ppenumShellItems);
}