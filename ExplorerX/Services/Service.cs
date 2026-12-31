using System;
using System.Collections.Concurrent;

namespace ExplorerX.Services; 

/// <summary>
/// 极简服务容器。
/// 替代 Microsoft.Extensions.DependencyInjection：项目实际仅使用 AddSingleton/Build/Resolve，
/// 原包装的 20+ 方法（Scoped/Transient/Replace/CreateScope 等）均为死代码。
/// </summary>
public static class Service {
	private static readonly ConcurrentDictionary<Type, Type> Registrations = new();
	private static readonly ConcurrentDictionary<Type, object> Singletons = new();

	public static void AddSingleton<TService, TImplement>()
		where TService : class
		where TImplement : class, TService {
		Registrations[typeof(TService)] = typeof(TImplement);
	}

	// 惰性单例，无需预构建
	public static void Build() { }

	public static T Resolve<T>() where T : class {
		var type = typeof(T);
		// 用 ConcurrentDictionary.GetOrAdd 替代"锁外 TryGetValue + 双重检查锁"：
		// 原先锁外的 TryGetValue 读的是普通 Dictionary，与锁内写入并发时
		// 可能读到扩容中的桶（异常或返回 null）。后台线程确有并发解析调用。
		// 注：工厂可能被并发执行多次（GetOrAdd 语义），但 DefaultLogger 的副作用
		// （重复配置 NLog、重复订阅 UnhandledException）必须避免，故对工厂加锁：
		var instance = Singletons.GetOrAdd(type, static t => {
			lock (SingletonCreationLock) {
				// 二次检查：并发进入时只让第一个创建
				if (Singletons.TryGetValue(t, out var existing)) {
					return existing;
				}
				var created = Activator.CreateInstance(Registrations[t])!;
				Singletons[t] = created;
				return created;
			}
		});
		return (T)instance;
	}

	/// <summary>单例创建锁：保证带副作用的服务（如日志）在并发解析时只被创建一次</summary>
	private static readonly object SingletonCreationLock = new();
}
