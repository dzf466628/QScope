// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Text;

/// <summary>
/// .NET 启动钩子（DOTNET_STARTUP_HOOKS 机制）。类型名与命名空间由运行时约定写死：
/// 必须是全局命名空间下的 <c>StartupHook</c>，且提供 <c>public static void Initialize()</c>。
///
/// 这里只做两件事：确认环境变量、记录钩子已加载（M1 的探针加载在下一步接）。
/// 钩子里的任何异常都必须吞掉——绝不能影响被测程序启动。
/// </summary>
public static class StartupHook
{
    public static void Initialize()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("QSCOPE_AGENT") != "1") return;

            string sid = Environment.GetEnvironmentVariable("QSCOPE_SESSION") ?? "nosession";
            string dir = Path.Combine(Path.GetTempPath());
            string file = Path.Combine(dir, "QSCOPE_hook_" + sid + ".log");

            var sb = new StringBuilder();
            sb.AppendLine("hook-loaded");
            sb.AppendLine("pid=" + System.Diagnostics.Process.GetCurrentProcess().Id);
            sb.AppendLine("runtime=" + Environment.Version);
            sb.AppendLine("workdir=" + (Environment.GetEnvironmentVariable("QSCOPE_WORKDIR") ?? ""));
            sb.AppendLine("base=" + AppContext.BaseDirectory);
            File.AppendAllText(file, sb.ToString());

            // 加载探针：默认与钩子同目录的 ..\probe\QScope.Arch.Wpf.Probe.dll，
            // 也允许用 QSCOPE_WPF_PROBE 指定（开发态两处构建产物不在一起）。
            string probe = Environment.GetEnvironmentVariable("QSCOPE_WPF_PROBE") ?? "";
            if (string.IsNullOrEmpty(probe))
            {
                string hookDir = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location) ?? "";
                probe = Path.GetFullPath(Path.Combine(hookDir, "..", "probe", "QScope.Arch.Wpf.Probe.dll"));
            }
            if (File.Exists(probe))
            {
                var asm = System.Reflection.Assembly.LoadFrom(probe);
                asm.GetType("QScope.Arch.Wpf.Probe.Installer")?.GetMethod("Install")?.Invoke(null, null);
                File.AppendAllText(file, "probe-loaded=" + probe + Environment.NewLine);
            }
            else
            {
                File.AppendAllText(file, "probe-missing=" + probe + Environment.NewLine);
            }
        }
        catch
        {
            // 绝不影响目标程序
        }
    }
}
