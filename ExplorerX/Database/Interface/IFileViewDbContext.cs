using System;
using System.Linq.Expressions;
using ExplorerX.Models;

namespace ExplorerX.Database.Interface; 

public interface IFileViewDbContext : IDatabase {
	FileView? FirstOrDefault(Expression<Func<FileView, bool>> match);

	/// <summary>
	/// v1.4.7（PF-014）：一次往返读取"本目录独立记录；无则回退全局默认记录"（单 SQL）。
	/// 调用方（导航加载视图状态）原先串行两次 await Task.Run 查询，无独立记录的目录每次多等一轮 UI 续体排队
	/// </summary>
	FileView? FirstOrDefaultOrGlobal(string fullPath);
	// v1.2.9：删除 Contains/Any（B4B-50）——全树零外部调用，死 API；对应实现已从 FileViewSqliteContext 移除
	void Add(FileView item);
	/// <summary>
	/// 由于不带Cache跟踪，所以需要手动更新数据
	/// </summary>
	/// <param name="item"></param>
	void Update(FileView item);

	/// <summary>
	/// 删除除指定路径外的所有记录（v1.2.20 C4「应用到所有文件夹」）：
	/// 清除各文件夹的独立视图记录，使全部文件夹回退到全局默认（仅保留 keepFullPath 指定的记录）
	/// </summary>
	void RemoveAllExcept(string keepFullPath);
}