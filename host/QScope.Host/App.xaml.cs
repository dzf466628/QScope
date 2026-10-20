// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using QScope.Host.Services;

namespace QScope.Host;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandled;
    }

    /// <summary>
    /// 手动建主窗口（App.xaml 里去掉了 StartupUri），这样能在建窗口之前先抢单实例锁：
    /// 第二个实例直接把已在跑的那个窗口顶到前台然后自己退出，避免两个进程互相覆盖
    /// %APPDATA%\QScope\projects 里的工程状态。
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!SingleInstance.TryAcquire())
        {
            Shutdown(0);
            return;
        }
        new MainWindow().Show();
    }

    private static void Log(string msg)
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope", "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // 超过 1MB 就重写：崩溃日志只保留最近的问题，防止无限增长
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length > 1024 * 1024)
                File.Delete(path);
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
