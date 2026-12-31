namespace ExplorerX.Definitions.Interfaces;

public interface IConfigureService {
	void Save(string key, object value);

	/// <summary>
	/// 暂存到buffer，1s之后再存储
	/// </summary>
	/// <param name="key"></param>
	/// <param name="value"></param>
	void SaveToBuffer(string key, object value);

	/// <summary>
	/// 立即把暂存的设置写入持久化存储（退出前调用，避免丢失最近 1 秒内的改动）
	/// </summary>
	void Flush();

	object? Load(string key, object? defaultValue = default);

	bool LoadBoolean(string key, bool defaultValue = default);

	int LoadInt(string key, int defaultValue = default);

	/// <summary>
	/// 读取 double 配置。默认值形参必须是 double——若声明为 int，传小数默认值（如 2.5）
	/// 在调用点就编译不过，且无法表达小数默认值语义
	/// </summary>
	double LoadDouble(string key, double defaultValue = default);

	string? LoadString(string key, string? defaultValue = default);

	bool Delete(string key);
}