using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ExplorerX.Shell32;

// 补 [ComImport]：接口必须同时具备 ComImport/Guid/InterfaceType 才能作为 COM 接口使用，
// 否则把 RCW 转换为该接口时会失败（SHAssocEnumHandlers 的 out 参数封送随即抛异常），
// 整个"打开方式"功能不可用
[ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IEnumAssocHandlers {
    // pceltFetched 原生是 ULONG*（32 位）：原声明 out int 宽度相同但符号语义错误，
    // 且与其它枚举器（IEnumIDList）保持一致统一用 uint
    [PreserveSig]
    int Next(int celt, out IAssocHandler rgelt, out uint pceltFetched);
}

[ComImport, Guid("f04061ac-1659-4a3f-a954-775aa57fc083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAssocHandler {
    void GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
    void GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
    void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string ppszPath, out int pIndex);
    [PreserveSig]
    int IsRecommended();
    void MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string pszDescription);
    void Invoke(IDataObject pdo);
    void CreateInvoker(IDataObject pdo, out /*IAssocHandlerInvoker*/ object invoker);
}

public enum AssocFilter {
	None = 0,
	Recommended = 1
}