using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using ExplorerX.Shell32;

namespace ExplorerX.Views;
public class OpenFolderDialog {
	/// <summary>
	/// Gets/sets folder in which dialog will be open.
	/// </summary>
	public string? InitialFolder { get; set; }

	/// <summary>
	/// Gets selected folder.
	/// </summary>
	public string? Folder { get; set; }

	public OpenFolderDialog() { }

	public OpenFolderDialog(string initialFolder) {
		InitialFolder = initialFolder;
	}

	public bool ShowDialog() {
		return ShowDialog(new WindowWrapper(IntPtr.Zero));
	}

	/// <summary>
	/// 以指定窗口句柄为属主显示对话框。
	/// v1.2.9 B4B-29：无参重载以 IntPtr.Zero 作属主（Show(NULL)），对话框不是真模态、
	/// 可被主窗口压到后面；调用方应传入实际窗口句柄，例如
	/// <c>new WindowInteropHelper(Window.GetWindow(this)).Handle</c>
	/// </summary>
	public bool ShowDialog(IntPtr ownerHandle) {
		return ShowDialog(new WindowWrapper(ownerHandle));
	}

	public bool ShowDialog(IWin32Window owner) {
		// ReSharper disable once SuspiciousTypeConversion.Global
		var frm = (IFileDialog)new FileOpenDialogRCW();
		frm.GetOptions(out var options);
		options |= FOS.PickFolders | FOS.ForceFileSystem | FOS.NoValidate | FOS.NoTestFileCreate | FOS.DontAddToRecent;
		frm.SetOptions(options);
		if (InitialFolder != null) {
			var riid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"); //IShellItem
			if (Shell32Interop.SHCreateItemFromParsingName(InitialFolder, null, riid, out var directoryShellItem) == 0) {
				frm.SetFolder(directoryShellItem);
			}
		}
		// v1.4.7（PF-043）：删除 DefaultFolder 属性及其恒假分支（全树从未赋值，SetDefaultFolder 调用不可达）

		if (frm.Show(owner.Handle) == 0) {
			if (frm.GetResult(out var shellItem) == 0) {
				if (shellItem.GetDisplayName(SIGDN.FileSysPath, out var pszString) == 0) {
					if (pszString != IntPtr.Zero) {
						try {
							Folder = Marshal.PtrToStringAuto(pszString);
							return true;
						} finally {
							Marshal.FreeCoTaskMem(pszString);
						}
					}
				}
			}
		}
		return false;
	}

	[ComImport, ClassInterface(ClassInterfaceType.None), TypeLibType(TypeLibTypeFlags.FCanCreate), Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
	internal class FileOpenDialogRCW { }
}
