using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ExplorerX.Utils;

namespace ExplorerX.Tests.Infrastructure;

/// <summary>
/// 测试程序集的模块初始化：WPF 的 pack URI（IconHelper 静态构造函数里的
/// pack://application:,,,/Assets/Image/Computer.png）默认按"入口程序集"解析，
/// 而测试进程的入口程序集是 testhost。这里把 ResourceAssembly 指向测试程序集本身，
/// 测试程序集已把 ExplorerX 的 Computer.png 以同名相对路径嵌入为 Resource。
/// 必须在任何 WPF 类型被访问之前执行，故用 ModuleInitializer。
/// </summary>
internal static class WpfModuleInitializer
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        try
        {
            // Application.ResourceAssembly 的 setter 在 WPF 静态构造完成后会抛
            // InvalidOperationException（已固定为入口程序集 testhost），只能直接改私有字段。
            // 必须在任何 pack URI 被解析之前完成（模块初始化时 WPF 尚未加载任何资源）。
            var field = typeof(Application).GetField(
                "_resourceAssembly",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var self = typeof(WpfModuleInitializer).Assembly;
            if (field != null && !ReferenceEquals(field.GetValue(null), self))
            {
                field.SetValue(null, self);
            }
        }
        catch
        {
            // 反射布局变化时保持原样，由 WpfTestHost 记录可见的失败原因
        }

        // v1.4.3（QA-2 补充修复）：模块初始化阶段即完成 WPF 宿主创建——
        // IconHelper 静态构造读取 Application.Current.Resources，若等首个测试在
        // 构造函数里调用 EnsureInitialized，xunit 会**并行**执行其他测试集合：
        // 并行测试/其后台 Task（如 CreateFileItem 的图标加载）可能在宿主线程
        // "new Application → 注入资源" 完成前触碰 IconHelper 静态构造 → NRE →
        // TypeInitializationException 进程级毒化（实测约 1/3 概率 74 例连带失败）。
        // 提前到模块初始化（任何测试执行前、单线程）完成，竞态窗口归零。
        // 失败时吞掉：EnsureInitialized 记录 InitializationError，首个用到宿主的
        // 测试仍会抛出可读的失败原因
        try
        {
            WpfTestHost.EnsureInitialized();
        }
        catch
        {
        }
    }
}

/// <summary>
/// 为需要在 WPF 环境中实例化模型/图标的测试提供一次性宿主：
/// 在专用 STA 线程上创建 <see cref="Application"/>、注入 IconHelper 所需的三个图标资源，
/// 并保持 Dispatcher 运行（静态资源与 BitmapImage 均在 UI 线程创建）。
/// </summary>
internal static class WpfTestHost
{
    private static readonly object Gate = new();
    private static bool _ready;
    private static Thread? _uiThread;

    /// <summary>宿主初始化失败时的异常（用于让测试快速失败并给出可读原因）</summary>
    internal static Exception? InitializationError { get; private set; }

    internal static bool IsReady => _ready;

    public static void EnsureInitialized()
    {
        if (_ready)
        {
            return;
        }

        lock (Gate)
        {
            if (_ready)
            {
                return;
            }

            if (InitializationError != null)
            {
                throw new InvalidOperationException("WPF 测试宿主不可用：" + InitializationError.Message, InitializationError);
            }

            Exception? error = null;
            using var done = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    // IconHelper 的静态构造函数只需要这三个 key 存在且类型为 DrawingImage；
                    // 用代码构造空图形，避免依赖 App.xaml / HandyControl 主题字典。
                    app.Resources["FolderDrawingImage"] = new DrawingImage();
                    app.Resources["EmptyFolderDrawingImage"] = new DrawingImage();
                    app.Resources["UnknownFileDrawingImage"] = new DrawingImage();
                    // 显式触发静态构造函数（含 Computer.png 的 pack URI 加载），确保失败点清晰可见
                    IconHelper.Initialize();
                }
                catch (Exception e)
                {
                    error = e;
                }
                finally
                {
                    done.Set();
                }

                if (error == null)
                {
                    Dispatcher.Run();
                }
            })
            {
                IsBackground = true,
                Name = "ExplorerX.Tests.WpfHost"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            if (!done.Wait(TimeSpan.FromSeconds(60)))
            {
                error = new TimeoutException("WPF 宿主初始化超时（60s）");
            }

            if (error != null)
            {
                InitializationError = error;
                throw new InvalidOperationException("WPF 测试宿主初始化失败：" + error.Message, error);
            }

            _uiThread = thread;
            _ready = true;
        }
    }
}
