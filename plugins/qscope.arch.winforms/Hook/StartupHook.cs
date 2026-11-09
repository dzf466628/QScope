// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Text;
using System.Linq;

/// <summary>WinForms 启动钩子（机制同 WPF 包）：按 QSCOPE_WINFORMS_PROBE 加载探针。</summary>
public static class StartupHook
{
    public static void Initialize()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("QSCOPE_AGENT") != "1") return;

            string sid = Environment.GetEnvironmentVariable("QSCOPE_SESSION") ?? "nosession";
            string file = Path.Combine(Path.GetTempPath(), "QSCOPE_hook_" + sid + ".log");
            var sb = new StringBuilder();
            sb.AppendLine("hook-loaded(winforms)");
            sb.AppendLine("pid=" + System.Diagnostics.Process.GetCurrentProcess().Id);
            sb.AppendLine("runtime=" + Environment.Version);
            File.AppendAllText(file, sb.ToString());

            string probe = Environment.GetEnvironmentVariable("QSCOPE_WINFORMS_PROBE") ?? "";
            if (string.IsNullOrEmpty(probe))
            {
                string hookDir = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location) ?? "";
                probe = Path.GetFullPath(Path.Combine(hookDir, "..", "probe", "QScope.Arch.Winforms.Probe.dll"));
            }
            if (File.Exists(probe))
            {
                var asm = System.Reflection.Assembly.LoadFrom(probe);
                // 类型全名按 csproj 的 RootNamespace 走（QScope.Arch.Winforms.Probe.Installer）；
                // 为免命名空间改动导致静默失联，按类名兜底再找一次。
                var installerType = asm.GetType("QScope.Arch.Winforms.Probe.Installer");
                if (installerType == null)
                    installerType = asm.GetTypes().FirstOrDefault(t => t.Name == "Installer");
                installerType?.GetMethod("Install")?.Invoke(null, null);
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
