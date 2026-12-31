using System;
using System.Threading.Tasks;
using ExplorerX.Database.Interface;

namespace ExplorerX.Database; 

internal static class DbMain {
	/// <summary>
	/// 文件夹视图状态的数据库。
	/// 注意：该实现是**同步阻塞的 SQLite 磁盘 IO**，UI 线程直接调用会卡界面，
	/// 调用方（如 FileTabViewModel）应使用 <c>Task.Run</c> 放到后台线程执行；
	/// 返回的对象不含 WPF 对象，可安全跨线程传递，但应用到绑定属性时仍需切回 UI 线程。
	/// </summary>
	public static IFileViewDbContext FileViewDbContext { get; } = new FileViewSqliteContext("FileViews.db");

	public static Task Initialize() {
		return FileViewDbContext.LoadAsync();
	}

	/// <summary>
	/// 数据库预热（v1.2.20 E2-1）。
	/// 首次查询额外承担 SQLite 连接建立 + 原生库（e_sqlite3）加载的固定成本——
	/// 本机实测 2 万项目录首次查询约 750ms/5000 项约 867ms（后续查询均 0~1ms）；
	/// 该成本若落在"首次目录加载"上会直接推迟首屏列表可用时间。
	/// 此处提前在后台线程执行一次查询（与窗口构造并行），把成本移出关键路径。
	/// 失败仅记日志——预热失败不影响正常功能（后续查询会自行完成初始化）。
	/// </summary>
	/// <param name="waitFor">可选前置任务（建表）；给定时预热等其完成后再查询，避免表未就绪</param>
	public static void WarmUp(Task? waitFor = null) {
		_ = Task.Run(async () => {
			try {
				if (waitFor != null) {
					await waitFor.ConfigureAwait(false);
				}
				// 查询键不可能与真实路径相同（Windows 路径不允许 '*'），目的仅为触发 SQLite 初始化
				var warmSw = System.Diagnostics.Stopwatch.StartNew();
				FileViewDbContext.FirstOrDefault(v => v.FullPath == "*warmup*");
				App.Log("[Database] 预热完成 耗时=" + warmSw.ElapsedMilliseconds + "ms");
			} catch (Exception e) {
				App.Log("[Database] 预热失败（不影响功能）: " + e.Message);
			}
		});
	}

	public static void Save() {
		FileViewDbContext.Save();
	}
}
