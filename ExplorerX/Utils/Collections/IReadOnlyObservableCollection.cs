using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;

namespace ExplorerX.Utils.Collections;

/// <summary>
/// 预留接口：ConcurrentObservableCollection.AsObservable 的公共门面（v1.2.7 主理人裁决保留，
/// 删除收益小于风险；当前无独立实现方，仅作为返回类型约束使用）
/// </summary>
public interface IReadOnlyObservableCollection<out T> : IReadOnlyList<T>, INotifyCollectionChanged, INotifyPropertyChanged { }
