// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Windows;
using System.Windows.Threading;
using QScope.Host.Services;
using QScope.Host.Views;

namespace QScope.Host;

public partial class App : Application
{
    /// <summary>
    /// 崩溃弹窗限流：同一个异常常发生在渲染/定时器回调里，弹窗本身又会触发渲染，
    /// 不限制就会一屏接一屏地弹，用户连"复制日志路径"的机会都没有。
    /// </summary>
    private readonly CrashPopupThrottle _crashThrottle = new();

    static App()
    {
        // 全局关掉键盘焦点的虚线框（用户明确不要）。
        // 大多数控件样式里已经各自设了 FocusVisualStyle=null；这里再兜一层，
        // 覆盖代码里临时创建的、没套样式的按钮/列表项。
        try
        {
            FrameworkElement.FocusVisualStyleProperty.OverrideMetadata(
                typeof(System.Windows.Controls.Control), new FrameworkPropertyMetadata(null));
        }
        catch { /* 元数据已被占用就跳过，不影响启动 */ }
    }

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
        Telemetry.Start();   // 匿名使用统计（HTSJ_DISABLE=1 可关；失败全部静默）
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Telemetry.Exit();    // 最后一次机会上报会话时长与功能计数（同步，最多 5 秒）
        base.OnExit(e);
    }

    /// <summary>
    /// UI 线程上的未处理异常：**写日志 → 限流 → 人话弹窗（堆栈收进「显示详情」）**。
    ///
    /// 为什么不再像以前那样直接把 e.Exception.ToString() 弹出来：那是给开发者看的，
    /// 而这个工具面向"不懂代码的小白"。用户能从弹窗里拿到的有用信息只有两件——
    /// 发生了什么（人话）+ 日志在哪（可以发给我）。堆栈仍然保留，只是折叠起来。
    /// 另外提示不再用系统 MessageBox（深色界面里弹白色方框），统一走 ThemedDialog。
    /// </summary>
    private void OnUnhandled(object s, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Write("UI: " + e.Exception);
        e.Handled = true;   // 不让程序直接崩：多数异常只坏掉当前这一下

        if (!_crashThrottle.ShouldShow(DateTime.Now, out int merged)) return;

        var mergedText = merged > 0
            ? $"\n\n（另外还有 {merged} 次同类错误，已合并，不再重复弹窗）"
            : "";
        ThemedDialog.Error(null, "QScope 遇到一个错误",
            "刚才那个操作没能完成，程序还在运行，可以继续使用。\n\n"
            + "如果反复出现，请把这个日志文件发给我：\n" + AppLog.LogPath
            + mergedText,
            detail: e.Exception.ToString());
    }

    private static void OnDomainUnhandled(object s, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex) AppLog.Write("Fatal: " + ex);
    }
}
