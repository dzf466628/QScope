// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QScope.Host.Services;

/// <summary>
/// 单实例保护。
///
/// 为什么需要：草稿与改动历史按工程存在同一个目录（%APPDATA%\QScope\projects），
/// 开两个 QScope 会让两个进程互相覆盖对方的工程状态。第二个实例改为「激活已有窗口后退出」。
///
/// 设 QSCOPE_ALLOW_MULTI=1 可跳过（自动化测试/需要多开对比时用）。
/// </summary>
public static class SingleInstance
{
    private const string MutexName = "QScope.SingleInstance.v1";
    private static Mutex? _mutex;

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);

    private const int SW_RESTORE = 9;

    /// <summary>
    /// 尝试抢占单实例。返回 true 表示本次是唯一实例、可以继续启动；
    /// 返回 false 表示已有实例在跑（此时已尽力把那个窗口顶到前台）。
    /// </summary>
    public static bool TryAcquire()
    {
        if (Environment.GetEnvironmentVariable("QSCOPE_ALLOW_MULTI") == "1")
            return true;

        try
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
            if (createdNew) return true;

            ActivateExisting();
            return false;
        }
        catch
        {
            // 拿不到互斥体（权限等）时不要卡住用户：放行，宁可多开也不要打不开
            return true;
        }
    }

    /// <summary>把已在运行的那个 QScope 窗口恢复并顶到前台。</summary>
    private static void ActivateExisting()
    {
        try
        {
            int me = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("QScope"))
            {
                using (p)
                {
                    if (p.Id == me) continue;
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
                    SetForegroundWindow(h);
                    return;
                }
            }
        }
        catch { /* 顶不到前台就算了，用户自己找窗口 */ }
    }
}
