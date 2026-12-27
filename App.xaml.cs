using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using MirrorSpeed.Services;

namespace MirrorSpeed;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private volatile bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 提权助手模式：只修改 hosts，然后以退出码返回，不创建主窗口。
        if (AccessHostsHelper.TryRun(e.Args, out var helperExitCode))
        {
            Shutdown(helperExitCode);
            return;
        }

        _showEvent = new EventWaitHandle(
            initialState: false, EventResetMode.AutoReset, name: @"Local\MirrorSpeed.ShowWindow");
        _instanceMutex = new Mutex(initiallyOwned: false, name: @"Local\MirrorSpeed.SingleInstance");
        try
        {
            _ownsMutex = _instanceMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
        }
        if (!_ownsMutex)
        {
            try { _showEvent.Set(); } catch { }
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        var listener = new Thread(ShowWindowListener) { IsBackground = true, Name = "MirrorSpeed.ShowWindow" };
        listener.Start();
    }

    private void ShowWindowListener()
    {
        try
        {
            while (!_exiting)
            {
                if (_showEvent == null || !_showEvent.WaitOne(500)) continue;
                if (_exiting) break;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (MainWindow is MainWindow window) window.ShowFromBackground();
                }));
            }
        }
        catch
        {
            // 退出过程中事件句柄被释放时忽略
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        try { _showEvent?.Set(); } catch { }
        if (_ownsMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
        }
        try { _instanceMutex?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // 系统注销/关机时不要因为访问加速开启而拦截窗口关闭；hosts 区块会在下次启动时被识别。
        if (MainWindow is MainWindow window) window.PrepareForSystemShutdown();
        base.OnSessionEnding(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MirrorSpeed");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n", Encoding.UTF8);
        }
        catch
        {
            // ignore
        }

        MessageBox.Show("MirrorSpeed 遇到了一个意外错误：\n\n" + e.Exception.Message + "\n\n详细信息已写入 %AppData%\\MirrorSpeed\\error.log",
            "MirrorSpeed", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
