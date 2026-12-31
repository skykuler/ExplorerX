namespace ExplorerX.Shell32;

// v1.2.8：为 IShellFolder2.GetDetailsOf 预留保留（原回收站详情列消费方已随回收站移除）。
// 保留原因（B3-05 教训）：它是 GetDetailsOf 的出参链一环，与接口 vtable 槽位保留决策同步。
public struct ShellDetails {
	public int fmt;
	public int cxChar;
	public StrRet str;
}
