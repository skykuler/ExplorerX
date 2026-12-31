using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;
using ExplorerX.Database.Interface;
using ExplorerX.Models;
using ExplorerX.Models.Enums;
using Microsoft.Data.Sqlite;

namespace ExplorerX.Database; 

/// <summary>
/// FileView（文件夹视图状态）的 SQLite 持久化。
/// 替代 SqlSugarCore：项目仅使用 Sqlite 子集，此实现直接基于 Microsoft.Data.Sqlite，
/// 避免拖入 SqlSugar 的全套数据库驱动（MySQL/Oracle/PG/达梦/金仓等约 15 个无用 DLL）。
/// 数据量极小（每条为单个文件夹的视图状态）。
/// 注意：本类的所有方法都是**同步阻塞的磁盘 IO**，调用方（尤其是 UI 线程）应自行用 Task.Run 放到后台线程执行。
/// </summary>
public class FileViewSqliteContext : IFileViewDbContext {
	private const string TableName = "FolderViewDbSet";

	private const string SelectColumns = "FullPath, PathType, SortBy, IsAscending, FileViewType, ItemWidth, ItemHeight, DetailListsData, GroupBy";

	/// <summary>
	/// 数据库文件路径；为 null 表示已降级为"不持久化"（所有写操作变空操作，读操作返回空）。
	/// 初始由 <see cref="ResolveDatabasePath"/> 决定；LoadAsync 建表失败时也会置 null 整体降级（B4B-13）
	/// </summary>
	private string? dbPath;

	public FileViewSqliteContext(string databaseFilename) {
		// 原实现直接在构造函数里创建目录且不处理异常：程序装在只读目录（如 Program Files）或磁盘受限时
		// 构造抛异常会让 DbMain 的静态初始化失败 → 整个应用起不来。
		// 现按"程序目录 Data → %LOCALAPPDATA%\ExplorerX → 不持久化"降级，任何情况下构造函数都不抛异常
		dbPath = ResolveDatabasePath(databaseFilename);
	}

	/// <summary>
	/// 依次尝试候选目录，返回可用的数据库完整路径；全部失败返回 null（降级为不持久化）
	/// </summary>
	private static string? ResolveDatabasePath(string databaseFilename) {
		var candidates = new List<string>();
		var appDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
		if (!string.IsNullOrEmpty(appDirectory)) {
			candidates.Add(Path.Combine(appDirectory, "Data"));
		}
		var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
		if (!string.IsNullOrEmpty(localAppData)) {
			candidates.Add(Path.Combine(localAppData, "ExplorerX"));
		}

		foreach (var directory in candidates) {
			try {
				Directory.CreateDirectory(directory);  // 目录已存在时不抛异常
				return Path.Combine(directory, databaseFilename);
			} catch (Exception e) {
				Log($"数据库目录不可用（{directory}）：{e.Message}，尝试降级");
			}
		}
		Log("数据库目录全部不可用，本次运行不持久化文件夹视图状态");
		return null;
	}

	private static void Log(string message) {
		// App.Log 自身吞掉所有异常（日志失败不影响主流程），此处不引用 Service：DbMain 在启动早期构造本类，
		// 此时日志服务可能尚未就绪，且其构造失败会直接 Environment.Exit
		App.Log("[Database] " + message);
	}

	private static SqliteConnection Open(string path) => new($"Data Source={path}");

	public Task LoadAsync() {
		var path = dbPath;
		if (path == null) {
			return Task.CompletedTask;  // 降级为不持久化：连表都不用建
		}
		return Task.Run(() => {
			try {
				using var conn = Open(path);
				conn.Open();
				using var cmd = conn.CreateCommand();
				cmd.CommandText = $"""
					CREATE TABLE IF NOT EXISTS {TableName} (
						FullPath TEXT PRIMARY KEY,
						PathType INTEGER,
						SortBy INTEGER,
						IsAscending INTEGER,
						FileViewType INTEGER,
						ItemWidth REAL,
						ItemHeight REAL,
						DetailListsData BLOB,
						GroupBy INTEGER)
					""";
				cmd.ExecuteNonQuery();
				// CREATE TABLE IF NOT EXISTS does not add columns to an existing database.
				// Migrate v1.3.8 files in place without discarding their saved views.
				cmd.CommandText = $"PRAGMA table_info({TableName})";
				using (var columns = cmd.ExecuteReader()) {
					var hasGroupBy = false;
					while (columns.Read()) {
						if (string.Equals(columns.GetString(1), "GroupBy", StringComparison.OrdinalIgnoreCase)) {
							hasGroupBy = true;
						}
					}
					if (!hasGroupBy) {
						columns.Close();
						cmd.CommandText = $"ALTER TABLE {TableName} ADD COLUMN GroupBy INTEGER";
						cmd.ExecuteNonQuery();
					}
				}
			} catch (Exception e) {
				// v1.2.9：启动期建表异常隔离（B4B-13）——ResolveDatabasePath 只验证目录可创建、
				// 不验证文件可写（只读部署目录/磁盘受限/文件被占用时 Open 或建表会抛）。
				// 原实现直接向上抛 → App 启动兜底弹窗并 Shutdown(-1)，与类注释"降级为不持久化、
				// 不阻碍启动"的承诺矛盾。现整体降级为 dbPath=null（后续读写全部走降级分支），不向上抛
				dbPath = null;
				Log("初始化失败，本次运行降级为不持久化：" + e.Message);
			}
		});
	}

	// Add/Update 即时落库，Save 无需队列（原 SqlSugar SaveQueues 的批处理语义对本场景无差异）
	public void Save() { }

	public Task SaveAsync() => Task.CompletedTask;

	public FileView? FirstOrDefault(Expression<Func<FileView, bool>> match) {
		var path = dbPath;
		if (path == null) {
			return null;
		}
		// 能翻译成 SQL 就走索引（FullPath 是主键）：原实现把整张表读进内存再逐条过滤，每次导航都全表扫描 + 分配一堆对象
		if (TryTranslate(match, out var where, out var parameters)) {
			using var conn = Open(path);
			conn.Open();
			using var cmd = conn.CreateCommand();
			cmd.CommandText = $"SELECT {SelectColumns} FROM {TableName} WHERE {where} LIMIT 1";
			AddParameters(cmd, parameters);
			using var reader = cmd.ExecuteReader();
			return reader.Read() ? ReadFileView(reader) : null;
		}

		// 谓词无法翻译（将来新增的复杂条件）：回退为全表扫描 + 内存过滤，保证语义不变，只是慢
		var predicate = match.Compile();
		foreach (var fv in QueryAll()) {
			if (predicate(fv)) {
				return fv;
			}
		}
		return null;
	}

	/// <summary>
	/// v1.4.7（PF-014）：一次往返读取"本目录独立记录；没有则回退全局默认记录"（单连接单 SQL）。
	/// 原调用侧对无独立记录的目录（绝大多数）串行两次 await Task.Run（两次线程池跳转 + 两次 Open/查询 +
	/// 两次 UI 线程续体排队）。这里按优先级一次取回：FullPath 精确匹配优先，其次 GlobalDefaultPath 记录。
	/// </summary>
	public FileView? FirstOrDefaultOrGlobal(string fullPath) {
		var path = dbPath;
		if (path == null) {
			return null;
		}
		using var conn = Open(path);
		conn.Open();
		using var cmd = conn.CreateCommand();
		cmd.CommandText = $"""
			SELECT {SelectColumns} FROM {TableName}
			WHERE FullPath IN ($p0, $p1)
			ORDER BY CASE WHEN FullPath = $p0 THEN 0 ELSE 1 END
			LIMIT 1
			""";
		cmd.Parameters.AddWithValue("$p0", fullPath);
		cmd.Parameters.AddWithValue("$p1", FileView.GlobalDefaultPath);
		using var reader = cmd.ExecuteReader();
		return reader.Read() ? ReadFileView(reader) : null;
	}

	// v1.2.9：删除 Contains(FileView)/Any(Expression)（B4B-50）——全树 grep 确认零外部调用
	// （DbMain 仅使用 LoadAsync/Save/FirstOrDefault/Add/Update），属死 API；如未来需要，
	// 可按 FirstOrDefault 的 TryTranslate 模式重新实现

	public void Add(FileView item) => Upsert(item);

	public void Update(FileView item) => Upsert(item);

	private void Upsert(FileView item) {
		var path = dbPath;
		if (path == null) {
			return;  // 降级为不持久化：写操作变空操作
		}
		using var conn = Open(path);
		conn.Open();
		using var cmd = conn.CreateCommand();
		cmd.CommandText = $"""
			INSERT OR REPLACE INTO {TableName} (FullPath, PathType, SortBy, IsAscending, FileViewType, ItemWidth, ItemHeight, DetailListsData, GroupBy)
			VALUES ($fullPath, $pathType, $sortBy, $isAscending, $fileViewType, $itemWidth, $itemHeight, $detailListsData, $groupBy)
			""";
		cmd.Parameters.AddWithValue("$fullPath", (object?)item.FullPath ?? DBNull.Value);
		cmd.Parameters.AddWithValue("$pathType", (int)item.PathType);
		cmd.Parameters.AddWithValue("$sortBy", (int)item.SortBy);
		cmd.Parameters.AddWithValue("$isAscending", item.IsAscending ? 1 : 0);
		cmd.Parameters.AddWithValue("$fileViewType", (int)item.FileViewType);
		cmd.Parameters.AddWithValue("$itemWidth", item.ItemWidth);
		cmd.Parameters.AddWithValue("$itemHeight", item.ItemHeight);
		cmd.Parameters.AddWithValue("$detailListsData", (object?)item.DetailListsData ?? DBNull.Value);
		cmd.Parameters.AddWithValue("$groupBy", item.GroupBy is { } groupBy ? (object)(int)groupBy : DBNull.Value);
		cmd.ExecuteNonQuery();
	}

	/// <summary>
	/// 删除除指定路径外的所有记录（v1.2.20 C4）。
	/// 调用方（"应用到所有文件夹"）会先 Upsert 全局默认记录再调用本方法，
	/// 因此 keepFullPath 指定的记录（= FileView.GlobalDefaultPath）始终存在。
	/// </summary>
	public void RemoveAllExcept(string keepFullPath) {
		var path = dbPath;
		if (path == null) {
			return;  // 降级为不持久化：写操作变空操作
		}
		using var conn = Open(path);
		conn.Open();
		using var cmd = conn.CreateCommand();
		cmd.CommandText = $"DELETE FROM {TableName} WHERE FullPath <> $keep";
		cmd.Parameters.AddWithValue("$keep", keepFullPath);
		cmd.ExecuteNonQuery();
	}

	/// <summary>
	/// 允许翻译为 WHERE 的列（白名单，属性名即列名）。
	/// 列名来自编译好的表达式树（不是用户输入），白名单是额外的保险，避免把任意成员名拼进 SQL
	/// </summary>
	private static readonly HashSet<string> KnownColumns = new(StringComparer.Ordinal) {
		nameof(FileView.FullPath),
		nameof(FileView.PathType),
		nameof(FileView.SortBy),
		nameof(FileView.IsAscending),
		nameof(FileView.FileViewType),
		nameof(FileView.ItemWidth),
		nameof(FileView.ItemHeight),
		nameof(FileView.DetailListsData)
	};

	/// <summary>
	/// 把 "v => v.Property == value"（可用 &amp;&amp; 连接）翻译成 WHERE 子句与参数。
	/// 翻译失败返回 false，调用方回退全表扫描（语义不变）
	/// </summary>
	private static bool TryTranslate(Expression<Func<FileView, bool>> match, out string where, out List<(string Name, object Value)> parameters) {
		var conditions = new List<string>();
		parameters = new List<(string Name, object Value)>();
		if (!TryTranslateBody(match.Body, conditions, parameters)) {
			where = string.Empty;
			parameters.Clear();
			return false;
		}
		where = string.Join(" AND ", conditions);
		return conditions.Count > 0;
	}

	private static bool TryTranslateBody(Expression body, List<string> conditions, List<(string Name, object Value)> parameters) {
		if (body is BinaryExpression { NodeType: ExpressionType.AndAlso } andAlso) {
			return TryTranslateBody(andAlso.Left, conditions, parameters) && TryTranslateBody(andAlso.Right, conditions, parameters);
		}
		// 目前只翻译等值比较（调用点只有 "v.FullPath == 路径" 这类）；其它形式（>、Contains 等）一律回退
		if (body is not BinaryExpression { NodeType: ExpressionType.Equal } equal) {
			return false;
		}
		var member = equal.Left as MemberExpression;
		var valueExpression = equal.Right;
		if (member == null) {
			member = equal.Right as MemberExpression;
			valueExpression = equal.Left;
		}
		if (member == null || !KnownColumns.Contains(member.Member.Name)) {
			return false;
		}
		if (!TryEvaluate(valueExpression, out var value)) {
			return false;
		}
		var name = "$p" + parameters.Count;
		conditions.Add($"{member.Member.Name} = {name}");
		parameters.Add((name, NormalizeValue(value)));
		return true;
	}

	/// <summary>
	/// 求值表达式的右侧（闭包变量/常量）。右侧引用了 lambda 参数等无法求值的情况返回 false
	/// </summary>
	private static bool TryEvaluate(Expression expression, out object? value) {
		try {
			// v1.4.7（PF-014）：快路径——常量 / 闭包成员（成员访问的实例是 ConstantExpression）
			// 直接取值，不再每次查询都 Expression.Compile() 动态编译（0.05–0.5ms/次，每次导航 1–3 次）。
			// 实际调用点只有 "v.FullPath == 闭包局部变量/常量" 两种形态。
			if (expression is ConstantExpression constant) {
				value = constant.Value;
				return true;
			}
			if (expression is MemberExpression { Expression: null or ConstantExpression } member
			    && member.Member is FieldInfo or PropertyInfo) {
				var closure = (member.Expression as ConstantExpression)?.Value;
				value = member.Member is FieldInfo field
					? field.GetValue(closure)
					: ((PropertyInfo)member.Member).GetValue(closure);
				return true;
			}
			// 其它形态（方法调用等）：回退动态编译，语义不变
			value = Expression.Lambda<Func<object?>>(Expression.Convert(expression, typeof(object))).Compile().Invoke();
			return true;
		} catch {
			value = null;
			return false;
		}
	}

	/// <summary>
	/// 归一化为 SQLite 参数支持的类型（枚举/布尔 Microsoft.Data.Sqlite 不接受）
	/// </summary>
	private static object NormalizeValue(object? value) => value switch {
		null => DBNull.Value,
		bool b => b ? 1 : 0,
		Enum e => Convert.ToInt64(e),
		_ => value!
	};

	private static void AddParameters(SqliteCommand cmd, List<(string Name, object Value)> parameters) {
		foreach (var (name, value) in parameters) {
			cmd.Parameters.AddWithValue(name, value);
		}
	}

	private static FileView ReadFileView(SqliteDataReader reader) => new() {
		FullPath = reader.IsDBNull(0) ? null : reader.GetString(0),
		PathType = (PathType)reader.GetInt32(1),
		SortBy = (DetailListType)reader.GetInt32(2),
		IsAscending = reader.GetInt32(3) != 0,
		FileViewType = (FileViewType)reader.GetInt32(4),
		ItemWidth = reader.GetDouble(5),
		ItemHeight = reader.GetDouble(6),
		DetailListsData = reader.IsDBNull(7) ? null : reader.GetFieldValue<byte[]>(7),
		GroupBy = reader.IsDBNull(8) ? null : (DetailListType)reader.GetInt32(8)
	};

	/// <summary>
	/// 全表读取：仅在谓词无法翻译成 SQL 时作为回退使用
	/// </summary>
	private IEnumerable<FileView> QueryAll() {
		var path = dbPath;
		if (path == null) {
			yield break;
		}
		using var conn = Open(path);
		conn.Open();
		using var cmd = conn.CreateCommand();
		cmd.CommandText = $"SELECT {SelectColumns} FROM {TableName}";
		using var reader = cmd.ExecuteReader();
		while (reader.Read()) {
			yield return ReadFileView(reader);
		}
	}
}
