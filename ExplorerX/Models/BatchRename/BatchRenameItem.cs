namespace ExplorerX.Models.BatchRename;

internal class BatchRenameItem : NotifyPropertyChangedBase {
	public FileListViewItem Item {
		get => item;
		set => SetField(ref item, value);
	}

	private FileListViewItem item;

	public string ReplacedName {
		get => replacedName;
		set {
			SetField(ref replacedName, value);
			// 用户修改了名称：清除重名冲突标记（列表不再标红），下次 ApplyRename 会重新预检
			HasConflict = false;
		}
	}

	private string replacedName;

	/// <summary>
	/// 重名冲突标记（B4A-11）：ApplyRename 预检发现该项新名与批内其他项或磁盘现有项冲突时为 true，
	/// 列表中该项标红；用户修改 ReplacedName 后自动清除
	/// </summary>
	public bool HasConflict {
		get => hasConflict;
		set => SetField(ref hasConflict, value);
	}

	private bool hasConflict;

	public BatchRenameItem(FileListViewItem item) {
		this.item = item;
		this.replacedName = item.DisplayText;
	}
}