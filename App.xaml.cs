using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace MirrorSpeed;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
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
