using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace QScope.Host;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandled;
    }

    private static void Log(string msg)
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope", "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss}] {msg}\n");
        }
        catch { }
    }

    private void OnUnhandled(object s, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("UI: " + e.Exception);
        MessageBox.Show(e.Exception.ToString(), "QScope 错误");
        e.Handled = true;
    }

    private static void OnDomainUnhandled(object s, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex) Log("Fatal: " + ex);
    }
}
