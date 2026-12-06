using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace ScreenLink.App;

public partial class App : Application
{
    private static readonly string LogPath = Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "ScreenLink.log");

    private Mutex? _instanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 单实例：避免误点多个文件时开出好几个一模一样的窗口。
        // 但 --send / --recv 是命令行直连模式，要允许并存。
        bool allowMulti = e.Args.Any(a =>
            a.Equals("--multi", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--send", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--recv", StringComparison.OrdinalIgnoreCase));
        if (!allowMulti)
        {
            _instanceMutex = new Mutex(true, @"Global\ScreenLink.SingleInstance", out bool created);
            if (!created)
            {
                MessageBox.Show(
                    "英达屏幕互联已经打开了，请到任务栏找一下。",
                    "英达屏幕互联", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log("AppDomain", args.ExceptionObject as Exception);

        DispatcherUnhandledException += (_, args) =>
        {
            Log("Dispatcher", args.Exception);
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log("Task", args.Exception);
            args.SetObserved();
        };

        Log("App", new Exception("=== 启动 === 参数: " + string.Join(" ", e.Args)));
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void Log(string tag, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{tag}]");
            if (ex is not null) sb.AppendLine(ex.ToString());
            sb.AppendLine();
            File.AppendAllText(LogPath, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }
}