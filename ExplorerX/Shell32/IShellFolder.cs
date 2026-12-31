using System;
using System.Runtime.InteropServices;

namespace ExplorerX.Shell32; 

/// <summary>
///  managed equivalent of IShellFolder interface
///  Pinvoke.net / Mod by Arik Poznanski - pooya parsa
///  Msdn:      http://msdn.microsoft.com/en-us/library/windows/desktop/bb775075(v=vs.85).aspx
///  Pinvoke:   http://pinvoke.net/default.aspx/Interfaces/IShellFolder.html
/// </summary>
/// <remarks>
/// 跨套间调用说明：IShellFolder 的实现来自各 shell 命名空间扩展，单元模型由实现方决定；
/// 在 STA 线程（如 UI 线程）获得的对象不要长期缓存到 MTA 工作线程直接调用，
/// 否则可能封送失败（E_NOINTERFACE/CO_E_NOT_SUPPORTED）。本项目中该接口仅做短暂使用并及时 Release。
/// 另：未标 PreserveSig 的方法失败时会抛 COMException，调用方需自行兜底。
/// </remarks>
[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid(Shell32Interop.IID_IShellFolder)]
internal interface IShellFolder {
	/// <summary>
	/// Translates a file object's or folder's display name into an item identifier list.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="hwnd">Optional window handle</param>
	/// <param name="pbc">Optional bind context that controls the parsing operation. This parameter is normally set to NULL. </param>
	/// <param name="pszDisplayName">Null-terminated UNICODE string with the display name</param>
	/// <param name="pchEaten">Pointer to a ULONG value that receives the number of characters of the display name that was parsed.</param>
	/// <param name="ppidl"> Pointer to an ITEMIDLIST pointer that receives the item identifier list for the object.</param>
	/// <param name="pdwAttributes">Optional parameter that can be used to query for file attributes.this can be values from the SFGAO enum</param>
	/// <remarks>v1.2.4（B3-03）：pchEaten/pdwAttributes 原生均为指针（ULONG*/SFGAOF*），
	/// 原按值声明会把垃圾值当指针传入，原生代码向其写入 → AccessViolation。
	/// 与 IShellFolder2 的重声明（ref uint/ref SFGAO）对齐；当前无调用点，属消除地雷</remarks>
	[PreserveSig]
	int ParseDisplayName(IntPtr hwnd, IntPtr pbc, string pszDisplayName, ref uint pchEaten, out IntPtr ppidl, ref SFGAO pdwAttributes);

	/// <summary>
	/// Allows a client to determine the contents of a folder by creating an item identifier enumeration object and returning its IEnumIDList interface.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="hwnd">If user input is required to perform the enumeration, this window handle should be used by the enumeration object as the parent window to take user input.</param>
	/// <param name="grfFlags">Flags indicating which items to include in the  enumeration. For a list of possible values, see the SHCONTF enum. </param>
	/// <param name="ppenumIDList">Address that receives a pointer to the IEnumIDList interface of the enumeration object created by this method. </param>
	[PreserveSig]
	int EnumObjects(IntPtr hwnd, SHCONT grfFlags, out IEnumIDList ppenumIDList);

	/// <summary>
	/// Retrieves an IShellFolder object for a subfolder.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="pidl">Address of an ITEMIDLIST structure (PIDL) that identifies the subfolder.</param>
	/// <param name="pbc">Optional address of an IBindCtx interface on a bind context object to be used during this operation.</param>
	/// <param name="riid">Identifier of the interface to return. </param>
	/// <param name="ppv">Address that receives the interface pointer.</param>
	[PreserveSig]
	int BindToObject(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);

	/// <summary>
	/// Requests a pointer to an object's storage interface.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="pidl">Address of an ITEMIDLIST structure that identifies the subfolder relative to its parent folder. </param>
	/// <param name="pbc">Optional address of an IBindCtx interface on a bind context object to be  used during this operation.</param>
	/// <param name="riid">Interface identifier (IID) of the requested storage interface.</param>
	/// <param name="ppv"> Address that receives the interface pointer specified by riid.</param>
	[PreserveSig]
	int BindToStorage(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);

	/// <summary>
	///	Positive A positive return value indicates that the first item should
	///	follow the second (pidl1 > pidl2).  Zero A return value of zero
	///	indicates that the two items are the same (pidl1 = pidl2).
	/// </summary>
	/// <param name="lParam">Value that specifies how the comparison  should be performed. The lower Sixteen bits of lParam define the sorting  rule.
	///  The upper sixteen bits of lParam are used for flags that modify the sorting rule. values can be from  the SHCIDS enum
	/// </param>
	/// <param name="pidl1">Pointer to the first item's ITEMIDLIST structure.</param>
	/// <param name="pidl2"> Pointer to the second item's ITEMIDLIST structure.</param>
	/// <returns></returns>
	[PreserveSig]
	int CompareIDs(int lParam, IntPtr pidl1, IntPtr pidl2);

	/// <summary>
	/// Requests an object that can be used to obtain information from or interact
	/// with a folder object.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="hwndOwner">Handle to the owner window.</param>
	/// <param name="riid">Identifier of the requested interface.</param>
	/// <param name="ppv">Address of a pointer to the requested interface. </param>
	[PreserveSig]
	int CreateViewObject(IntPtr hwndOwner, [In] ref Guid riid, out IntPtr ppv);

	/// <summary>
	/// Retrieves the attributes of one or more file objects or subfolders.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="cidl">Number of file objects from which to retrieve attributes. </param>
	/// <param name="apidl">Address of an array of pointers to ITEMIDLIST structures, each of which  uniquely identifies a file object relative to the parent folder.</param>
	/// <param name="rgfInOut">Address of a single ULONG value that, on entry contains the attributes that the caller is
	/// requesting. On exit, this value contains the requested attributes that are common to all of the specified objects. this value can be from the SFGAO enum
	/// </param>
	[PreserveSig]
	int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] apidl, out SFGAO rgfInOut);

	/// <summary>
	/// Retrieves an OLE interface that can be used to carry out actions on the
	/// specified file objects or folders. Return value: error code, if any
	/// </summary>
	/// <param name="hwndOwner">Handle to the owner window that the client should specify if it displays a dialog box or message box.</param>
	/// <param name="cidl">Number of file objects or subfolders specified in the apidl parameter. </param>
	/// <param name="apidl">Address of an array of pointers to ITEMIDLIST  structures, each of which  uniquely identifies a file object or subfolder relative to the parent folder.</param>
	/// <param name="riid">Identifier of the COM interface object to return.</param>
	/// <param name="rgfReserved"> Reserved. </param>
	/// <param name="ppv">Pointer to the requested interface.</param>
	[PreserveSig]
	int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] apidl, [In] ref Guid riid, uint rgfReserved, out IntPtr ppv);

	/// <summary>
	/// Retrieves the display name for the specified file object or subfolder.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="pidl">Address of an ITEMIDLIST structure (PIDL)  that uniquely identifies the file  object or subfolder relative to the parent  folder. </param>
	/// <param name="uFlags">Flags used to request the type of display name to return. For a list of possible values. </param>
	/// <param name="pName"> Address of a STRRET structure in which to return the display name.</param>
	[PreserveSig]
	int GetDisplayNameOf(IntPtr pidl, SHGDN uFlags, out StrRet pName);

	/// <summary>
	/// Sets the display name of a file object or subfolder, changing the item
	/// identifier in the process.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="hwnd"> Handle to the owner window of any dialog or message boxes that the client displays.</param>
	/// <param name="pidl"> Pointer to an ITEMIDLIST structure that uniquely identifies the file object or subfolder relative to the parent folder. </param>
	/// <param name="pszName"> Pointer to a null-terminated string that specifies the new display name.</param>
	/// <param name="uFlags">Flags indicating the type of name specified by  the lpszName parameter. For a list of possible values, see the description of the SHGNO enum.</param>
	/// <param name="ppidlOut"></param>
	[PreserveSig]
	int SetNameOf(IntPtr hwnd, IntPtr pidl, string pszName, SHGDN uFlags, out IntPtr ppidlOut);
}

/// <summary>
/// Extends the capabilities of IShellFolder. Its methods provide a variety of information about the contents of a Shell folder.
/// </summary>
[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid(Shell32Interop.IID_IShellFolder2)]
internal interface IShellFolder2 : IShellFolder {
	#region IShellFolder overrides for COM/C# compatibility.

	/// <summary>
	/// Translates the display name of a file object or a folder into an item identifier list.
	/// </summary>
	/// <param name="hwnd">A window handle. The client should provide a window handle if it displays a dialog or message box. Otherwise set hwnd to NULL.</param>
	/// <param name="pbc">Optional. A pointer to a bind context used to pass parameters as inputs and outputs to the parsing function.</param>
	/// <param name="pszDisplayName">A null-terminated Unicode string with the display name.</param>
	/// <param name="pchEaten">A pointer to a ULONG value that receives the number of characters of the display name that was parsed. If your application does not need this information, set pchEaten to NULL, and no value will be returned.</param>
	/// <param name="ppidl">When this method returns, contains a pointer to the PIDL for the object.</param>
	/// <param name="pdwAttributes">The value used to query for file attributes. If not used, it should be set to NULL.</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	/// <remarks>v1.2.4（B3-03）：基接口参数修正为 ref 后两处签名一致，与下方其它重声明一样加 new 消除 CS0108</remarks>
	[PreserveSig]
	new int ParseDisplayName(IntPtr hwnd, IntPtr pbc, string pszDisplayName, ref uint pchEaten, out IntPtr ppidl, ref SFGAO pdwAttributes);

	/// <summary>
	/// Allows a client to determine the contents of a folder by creating an item identifier enumeration object and returning its IEnumIDList interface.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="hwnd">If user input is required to perform the enumeration, this window handle should be used by the enumeration object as the parent window to take user input.</param>
	/// <param name="grfFlags">Flags indicating which items to include in the  enumeration. For a list of possible values, see the SHCONTF enum.</param>
	/// <param name="ppenumIDList">Address that receives a pointer to the IEnumIDList interface of the enumeration object created by this method.</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int EnumObjects(IntPtr hwnd, SHCONT grfFlags, out IEnumIDList ppenumIDList);

	/// <summary>
	/// Retrieves an IShellFolder object for a subfolder.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="pidl">Address of an ITEMIDLIST structure (PIDL) that identifies the subfolder.</param>
	/// <param name="pbc">Optional address of an IBindCtx interface on a bind context object to be used during this operation.</param>
	/// <param name="riid">Identifier of the interface to return.</param>
	/// <param name="ppv">Address that receives the interface pointer.</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int BindToObject(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);

	/// <summary>
	/// Requests a pointer to an object's storage interface.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="pidl">Address of an ITEMIDLIST structure that identifies the subfolder relative to its parent folder.</param>
	/// <param name="pbc">Optional address of an IBindCtx interface on a bind context object to be  used during this operation.</param>
	/// <param name="riid">Interface identifier (IID) of the requested storage interface.</param>
	/// <param name="ppv">Address that receives the interface pointer specified by riid.</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int BindToStorage(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);

	/// <summary>
	/// Determines the relative order of two file objects or folders, given
	/// their item identifier lists. Return value: If this method is
	/// successful, the CODE field of the HRESULT contains one of the
	/// following values (the code can be retrived using the helper function
	/// GetHResultCode): Negative A negative return value indicates that the first item should precede the second (pidl1 &lt; pidl2).
	/// Positive A positive return value indicates that the first item should
	/// follow the second (pidl1 &gt; pidl2).  Zero A return value of zero
	/// indicates that the two items are the same (pidl1 = pidl2).
	/// </summary>
	/// <param name="lParam">Value that specifies how the comparison  should be performed. The lower Sixteen bits of lParam define the sorting  rule.
	/// The upper sixteen bits of lParam are used for flags that modify the sorting rule. values can be from  the SHCIDS enum</param>
	/// <param name="pidl1">Pointer to the first item's ITEMIDLIST structure.</param>
	/// <param name="pidl2">Pointer to the second item's ITEMIDLIST structure.</param>
	/// <returns></returns>
	[PreserveSig]
	new int CompareIDs(int lParam, IntPtr pidl1, IntPtr pidl2);

	/// <summary>
	/// Requests an object that can be used to obtain information from or interact
	/// with a folder object.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="hwndOwner">Handle to the owner window.</param>
	/// <param name="riid">Identifier of the requested interface.</param>
	/// <param name="ppv">Address of a pointer to the requested interface.</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int CreateViewObject(IntPtr hwndOwner, [In] ref Guid riid, out IntPtr ppv);

	/// <summary>
	/// Retrieves the attributes of one or more file objects or subfolders.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="cidl">Number of file objects from which to retrieve attributes.</param>
	/// <param name="apidl">Address of an array of pointers to ITEMIDLIST structures, each of which  uniquely identifies a file object relative to the parent folder.</param>
	/// <param name="rgfInOut">Address of a single ULONG value that, on entry contains the attributes that the caller is
	/// requesting. On exit, this value contains the requested attributes that are common to all of the specified objects. this value can be from the SFGAO enum</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] apidl, out SFGAO rgfInOut);

	/// <summary>
	/// Retrieves an OLE interface that can be used to carry out actions on the
	/// specified file objects or folders. Return value: error code, if any
	/// </summary>
	/// <param name="hwndOwner">Handle to the owner window that the client should specify if it displays a dialog box or message box.</param>
	/// <param name="cidl">Number of file objects or subfolders specified in the apidl parameter.</param>
	/// <param name="apidl">Address of an array of pointers to ITEMIDLIST  structures, each of which  uniquely identifies a file object or subfolder relative to the parent folder.</param>
	/// <param name="riid">Identifier of the COM interface object to return.</param>
	/// <param name="rgfReserved">Reserved.</param>
	/// <param name="ppv">Pointer to the requested interface.</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] apidl, [In] ref Guid riid, uint rgfReserved, out IntPtr ppv);

	/// <summary>
	/// Retrieves the display name for the specified file object or subfolder.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="pidl">Address of an ITEMIDLIST structure (PIDL)  that uniquely identifies the file  object or subfolder relative to the parent  folder.</param>
	/// <param name="uFlags">Flags used to request the type of display name to return. For a list of possible values.</param>
	/// <param name="pName">Address of a STRRET structure in which to return the display name.</param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int GetDisplayNameOf(IntPtr pidl, SHGDN uFlags, out StrRet pName);

	/// <summary>
	/// Sets the display name of a file object or subfolder, changing the item
	/// identifier in the process.
	/// Return value: error code, if any
	/// </summary>
	/// <param name="hwnd">Handle to the owner window of any dialog or message boxes that the client displays.</param>
	/// <param name="pidl">Pointer to an ITEMIDLIST structure that uniquely identifies the file object or subfolder relative to the parent folder.</param>
	/// <param name="pszName">Pointer to a null-terminated string that specifies the new display name.</param>
	/// <param name="uFlags">Flags indicating the type of name specified by  the lpszName parameter. For a list of possible values, see the description of the SHGNO enum.</param>
	/// <param name="ppidlOut"></param>
	/// <returns>
	/// If this method succeeds, it returns S_OK. Otherwise, it returns an HRESULT error code.
	/// </returns>
	[PreserveSig]
	new int SetNameOf(IntPtr hwnd, IntPtr pidl, string pszName, SHGDN uFlags, out IntPtr ppidlOut);

	#endregion

	// ── IShellFolder2 扩展方法 ─────────────────────────────────────
	// v1.2.8：GetDetailsOf 为预留保留——原回收站详情列消费方（RecycleBinItem.GetDetailOf）已随回收站移除，
	// 保留声明与 vtable 槽位（B3-05 教训：接口中段不可直删，需 _VtblGap 占位）；
	// ShellDetails/StrRet 是它的出参链，一并保留。
	// v1.2.4（B3-05 修正）：删除的仅是确认零调用的 5 个方法：GetDefaultSearchGUID/EnumSearches/GetDefaultColumn/
	// GetDefaultColumnState/GetDetailsEx（连同 IEnumExtraSearch/PropertyKey）。
	// 注意：COM 接口不能删"中间槽位"——vtable 槽位顺序由原生 ABI 固定，
	// GetDetailsOf（原生第 16 槽，IShellFolder 的 10 槽之后第 6 个）必须保持在正确位置，
	// 因此用 _VtblGap 占位跳过被删的 5 个槽位。
	// 命名规则：_VtblGapX_Y 中 Y = 跳过的槽数（X 仅用于唯一命名，runtime 忽略）。
	// 尾部的 MapColumnToSCID 同为零调用，位于 GetDetailsOf 之后，可直接不声明。

	/// <summary>跳过 GetDefaultSearchGUID/EnumSearches/GetDefaultColumn/GetDefaultColumnState/GetDetailsEx 共 5 个槽位（v1.2.4 B3-05）</summary>
	[PreserveSig]
	void _VtblGap0_5(); // skip 5 methods

	/// <summary>
	/// Gets detailed information, identified by a column index, on an item in a Shell folder.
	/// </summary>
	/// <param name="pidl">PIDL of the item for which you are requesting information. This method accepts only single-level PIDLs. The structure must contain exactly one SHITEMID structure followed by a terminating zero. If this parameter is set to NULL, the title of the information field specified by iColumn is returned.</param>
	/// <param name="iColumn">The zero-based index of the desired information field. It is identical to the column number of the information as it is displayed in a Windows Explorer Details view.</param>
	/// <param name="psd">The zero-based index of the desired information field. It is identical to the column number of the information as it is displayed in a Windows Explorer Details view.</param>
	/// <returns>Returns S_OK if successful, or a COM error value otherwise.</returns>
	[PreserveSig]
	int GetDetailsOf(IntPtr pidl, uint iColumn, out ShellDetails psd);
}