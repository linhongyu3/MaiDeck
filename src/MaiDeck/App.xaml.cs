using System.IO;
using System.Windows;
using System.Windows.Threading;
using MaiDeck.Services;

namespace MaiDeck;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try { LogError(args.ExceptionObject as Exception); } catch { }
        };
        try
        {
            var win = new MainWindow();
            MainWindow = win;
            win.Show();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show("MaiDeck 启动失败：\n" + ex.Message, "MaiDeck", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception);
        e.Handled = true;
        try
        {
            MessageBox.Show("出现了一个未预期的错误（已记录到程序 data\\logs）：\n" + e.Exception.Message,
                "MaiDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch
        {
            // ignore
        }
    }

    private static void LogError(Exception? ex)
    {
        if (ex is null) return;
        try
        {
            var dir = Path.Combine(GamePaths.DefaultProgramDataDir(), "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"),
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch
        {
            // best effort
        }
    }
}
