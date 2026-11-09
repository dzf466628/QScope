// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.UI.Xaml;

namespace QScopeWinUiDemo;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "ui-unhandled.txt"),
                e.Message + "\n" + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "appdomain-unhandled.txt"),
                e.ExceptionObject?.ToString() ?? "null");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
            System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "activated.txt"), "ok");
        }
        catch (Exception ex)
        {
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "launch-error.txt"), ex.ToString());
            throw;
        }
    }
}
