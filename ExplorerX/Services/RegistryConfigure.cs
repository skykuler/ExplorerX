using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using ExplorerX.Definitions.Interfaces;
using ExplorerX.Utils;
using Microsoft.Win32;

namespace ExplorerX.Services;

/// <summary>
/// 用于处理配置，基于注册表
/// </summary>
[SupportedOSPlatform("windows")]
public class RegistryConfigure : IConfigureService {
	/// <summary>
	/// 注册表根键；为 null 表示已降级为"内存模式"（B4B-15）：读取返回默认值、写入与删除为无操作，
	/// 设置仅存活于本次会话（不持久化）。降级在构造期注册表不可访问时发生，不影响启动
	/// </summary>
	// v1.3.8（结构性 P2 修复）：改为非 readonly —— Dispose 时置 null，让所有 Load* 的 null 检查在"释放之后"真正生效
	// （原先 readonly 无法置空：退出阶段任何 Load* 都会在已释放的 RegistryKey 上抛 ObjectDisposedException）
	private RegistryKey? registryRootKey;
	private readonly DelayAction saveToBufferDelayAction;
	private readonly Dictionary<string, object> saveBuffer = new();

	public RegistryConfigure() {
		const string newPath = @"Software\Dear.Va\ExplorerX";
		const string oldPath = @"Software\Dear.Va\ExplorerEx";   // 更名（ExplorerEx → ExplorerX）前的旧设置位置

		// v1.2.9：构造整体 try/catch（B4B-15）——键存在但无写权限时 OpenSubKey 抛异常（而非返回 null）、
		// CreateSubKey 在受限环境下同样可抛；原实现会让 Settings.Load → 启动失败退出。
		// 同文件的 Save/Dispose/Migrate 均有隔离，唯独这条启动关键路径没有。
		// 失败降级为 registryRootKey=null（下方所有 API 都按 null 容忍，见各方法）
		try {
			MigrateFromOldKey(newPath, oldPath);

			registryRootKey = Registry.CurrentUser.OpenSubKey(newPath, true) ??
			                  Registry.CurrentUser.CreateSubKey(newPath, true);
		} catch (Exception e) {
			registryRootKey = null;
			App.Log("[Configure] 注册表初始化失败，已降级为内存模式（设置不持久化）: " + e.Message);
		}

		saveToBufferDelayAction = new DelayAction(TimeSpan.FromSeconds(1), SaveBuffer);
	}

	/// <summary>
	/// 首次运行（更名后）时，把旧版（ExplorerEx）的设置整体复制到新键，
	/// 避免用户所有个性化设置丢失。
	/// 仅当"新键不存在或为空"且"旧键有内容"时执行；
	/// 旧键保留不删，便于回退到旧版本。
	/// </summary>
	private static void MigrateFromOldKey(string newPath, string oldPath) {
		try {
			using var oldKey = Registry.CurrentUser.OpenSubKey(oldPath);
			if (oldKey == null || oldKey.ValueCount == 0) {
				return;   // 无旧设置可迁移
			}
			using var newKey = Registry.CurrentUser.OpenSubKey(newPath);
			if (newKey != null && newKey.ValueCount > 0) {
				return;   // 新键已有设置，不覆盖
			}
			using var createKey = Registry.CurrentUser.CreateSubKey(newPath);
			if (createKey == null) {
				return;
			}
			foreach (var name in oldKey.GetValueNames()) {
				try {
					var value = oldKey.GetValue(name);
					if (value != null) {
						createKey.SetValue(name, value, oldKey.GetValueKind(name));
					}
				} catch {
					// 单项复制失败（类型不支持等）不影响其它项
				}
			}
			App.Log("[Migration] 已从旧版设置迁移 " + oldKey.ValueCount + " 项（" + oldPath + " → " + newPath + "）");
		} catch (Exception e) {
			// 迁移失败不阻塞启动：用户从默认设置开始，旧键仍完整保留
			App.Log("[Migration] 设置迁移失败: " + e.Message);
		}
	}

	public void Save(string key, object value) {
		if (registryRootKey == null) {
			return;  // 内存模式（B4B-15）：写入无操作
		}
		try {
			// V129-01：double 显式按 InvariantCulture 序列化后再写入——SetValue(object) 对
			// 非 int/string/byte[] 类型走 value.ToString()（CurrentCulture），de-DE 下 0.8 存成 "0,8"，
			// 与读取端的 Invariant 解析（B4B-48）不匹配 → 设置无法持久化（写入端、读取端必须对严）。
			// int/bool/string 等保持原样（REG_DWORD/REG_SZ 语义不变）
			registryRootKey.SetValue(key, value is double d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : value);
		} catch (Exception e) {
			// 注册表写入失败（权限/键被删）不应让调用方崩溃；由上层决定是否提示
			App.Log("[Configure] 写入设置失败 " + key + ": " + e.Message);
		}
	}

    public void SaveToBuffer(string key, object value) {
	    lock (saveBuffer) {
			saveBuffer[key] = value;
	    }

		saveToBufferDelayAction.Start();
    }

	/// <summary>
	/// 立即把缓冲中的设置写入注册表（用于退出前强制落盘）。
	/// 原先仅在延迟计时到期后才写，用户改设置后 1 秒内退出会丢失该设置。
	/// </summary>
	public void Flush() {
		// 先让延迟任务作废，再由本方法同步落盘（避免并发重复写入）
		saveToBufferDelayAction.Stop();
		SaveBuffer();
	}

    private void SaveBuffer() {
	    // v1.3.8（结构性 P2 修复）：锁内**只做拷贝 + 清空**，出锁后再逐项落盘。
	    // 原实现在锁内做注册表写与日志写（Save 内部），而 UI 线程的 SaveToBuffer 也要拿这把锁 ——
	    // 注册表在漫游配置 / 安全软件拦截下可能耗时数百毫秒，表现为"改设置时偶发卡顿"。
	    // 拷出后再写：延迟任务与 UI 线程都不会被 I/O 阻塞，语义不变（缓冲已清空，不会重复写）。
	    List<KeyValuePair<string, object>> pending;
	    lock (saveBuffer) {
		    if (saveBuffer.Count == 0) {
			    return;
		    }
		    pending = new List<KeyValuePair<string, object>>(saveBuffer);
		    saveBuffer.Clear();
	    }
	    foreach (var (key, value) in pending) {
		    Save(key, value);
	    }
    }

	/// <summary>
	/// 释放注册表键句柄（进程退出时调用；原先从不释放）
	/// </summary>
	public void Dispose() {
		try {
			registryRootKey?.Dispose();
			registryRootKey = null;   // v1.3.8：释放后置空，后续 Load* 走 null 分支返回默认值
		} catch {
			// 退出路径：释放失败无需处理
		}
	}

    /// <summary>
    /// v1.3.8（结构性 P2 修复）：统一的"安全读"。
    /// 原实现 Load* 全部直接 rootKey?.GetValue(...)，两种情形会抛：
    ///   ① Dispose 之后（RegistryKey 已释放 -> ObjectDisposedException）
    ///   ② 注册表被外部删除 / 权限变更（IOException / SecurityException）
    /// 而 Load* 的调用点遍布 UI 绑定（如 Settings.IsDarkMode），异常会直接影响界面。
    /// </summary>
    private object? TryGetValue(string key) {
	    var root = registryRootKey;
	    if (root == null) {
		    return null;
	    }
	    try {
		    return root.GetValue(key);
	    } catch (Exception ex) {
		    App.Log("[Registry] 读取设置失败（按默认值处理）: " + key + " | " + ex.Message);
		    return null;
	    }
    }

    public object? Load(string key, object? defaultValue = default) {
		return TryGetValue(key) ?? defaultValue;
	}

	public bool LoadBoolean(string key, bool defaultValue = default) {
		return bool.TryParse(TryGetValue(key)?.ToString(), out var value) ? value : defaultValue;
	}

	public int LoadInt(string key, int defaultValue = default) {
		return int.TryParse(TryGetValue(key)?.ToString(), out var value) ? value : defaultValue;
	}

	public double LoadDouble(string key, double defaultValue = default) {
		// v1.2.9：解析改用 InvariantCulture（B4B-48）——原依赖 CurrentCulture：
		// 系统区域变更（如 de-DE）后存储的 "2.5" 会被解析成 25（"." 是千位分隔符）。
		// V129-01 收尾：再补 CurrentCulture 双格式兜底——兼容本修复之前按区域格式写入的旧值
		// （如 de-DE 的 "0,8"）；写入端已统一 Invariant（见 Save），新值走第一分支即可命中
		var raw = TryGetValue(key)?.ToString();
		if (raw == null) {
			return defaultValue;
		}
		if (double.TryParse(raw, System.Globalization.NumberStyles.Float,
				System.Globalization.CultureInfo.InvariantCulture, out var value)) {
			return value;
		}
		return double.TryParse(raw, System.Globalization.NumberStyles.Float,
			System.Globalization.CultureInfo.CurrentCulture, out value) ? value : defaultValue;
	}

	public string? LoadString(string key, string? defaultValue = default) {
		return TryGetValue(key)?.ToString() ?? defaultValue;
	}

	public bool Delete(string key) {
		if (registryRootKey == null) {
			return false;  // 内存模式（B4B-15）：删除无操作
		}
		try {
			registryRootKey.DeleteValue(key, true);
			// v1.2.10（V129-07）：删除成功后同步清理缓冲中的同名待写值——否则 1 秒内的
			// "先写后删"（如设置先写入缓冲、随后被置 null 走 Delete）会在延迟 Flush 时
			// 被缓冲旧值写回，即"删除复活"。由此写入（SaveToBuffer）与删除（Delete）
			// 保持同一"后操作生效"语义
			lock (saveBuffer) {
				saveBuffer.Remove(key);
			}
		} catch (Exception ex) {
			// v1.3.5（P2 修复）：返回值 false 同时代表"键不存在"与"删除失败"，
			// 而调用方（SettingsItem.Value setter）忽略返回值 —— 删除失败会静默，
			// 表现为该设置项下次启动"复活"。至少留下日志。
			App.Log("[Registry] 删除设置失败: " + key + " | " + ex.Message);
			return false;
		}
		return true;
	}
}
