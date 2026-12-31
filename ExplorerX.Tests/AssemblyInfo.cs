using Xunit;

// 测试套件中有大量 WPF（Application/Dispatcher）与进程级静态状态（CurrentCulture、临时目录），
// 并行执行会互相干扰；用例总数不多，串行执行的额外耗时可以接受。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
