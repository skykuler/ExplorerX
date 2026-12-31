using System;

namespace ExplorerX.Definitions.Interfaces;

public interface ILoggerService {
	void Log(LogLevel level, object message, bool showOutput = false);
	void Debug(object message, bool showOutput = false);
	void Info(object message, bool showOutput = false);
	void Warn(object message, bool showOutput = false);
	void Error(object message, bool showOutput = false);

	// v1.2.9：默认值统一为 false（B4B-51）——原接口默认 true、DefaultLogger 实现默认 false，
	// 调用点省略参数时两边行为不一致；统一为 false（异常仍写日志，仅不弹 UI）
	void Exception(Exception e, bool showOutput = false);
}

public enum LogLevel {
	Debug,
	Info,
	Warn,
	Error
}
