// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QScope.Host.Models;
using QScope.Host.Services;
namespace QScope.Host;

// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
// MainWindow 的 partial 拆分（OPT-044）：Python 解释器定位（venv / 注册表 / py 启动器 / PATH）
// 只做剪切-粘贴，不改任何逻辑；所有实例成员与主文件共享同一个 partial 类。
public partial class MainWindow : Window
{
    private void BtnPython_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 python.exe",
            Filter = "Python|python.exe|可执行文件|*.exe",
        };
        if (dlg.ShowDialog(this) == true)
        {
            _pythonExe = dlg.FileName;
            TxtPython.Text = _pythonExe;
        }
    }

    /// <summary>工程内虚拟环境候选目录（.venv 优先）。</summary>
    private static readonly string[] VenvDirs = { ".venv", "venv", "env" };

    private static string? FindVenvPython(string workdir)
    {
        foreach (var dir in VenvDirs)
        {
            var p = Path.Combine(workdir, dir, "Scripts", "python.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// 全局 Python 探测，按可靠性依次尝试：
    /// 1) 注册表 PythonCore 安装信息（HKCU 用户级优先，再 HKLM）；
    /// 2) 常见安装目录枚举（%LOCALAPPDATA%\Programs\Python\Python3xx、C:\Python3xx），取最高版本；
    /// 3) py launcher（py -3）；
    /// 4) PATH 中的 python.exe（用 where.exe 查找，排除 Microsoft Store 占位 stub）。
    /// </summary>
    private static string? FindGlobalPython()
        => FindPythonFromRegistry()
           ?? FindPythonFromCommonDirs()
           ?? FindPythonFromPyLauncher()
           ?? FindPythonFromPath();

    private static string? FindPythonFromRegistry()
    {
        string[] subPaths = { @"SOFTWARE\Python\PythonCore", @"SOFTWARE\WOW6432Node\Python\PythonCore" };
        foreach (var sub in subPaths)
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                try
                {
                    using var root = hive.OpenSubKey(sub);
                    if (root == null) continue;
                    var versions = root.GetSubKeyNames()
                        .Select(name => Version.TryParse(name, out var v) ? (name, ver: (Version?)v) : (name, ver: null))
                        .Where(x => x.ver != null)
                        .OrderByDescending(x => x.ver)
                        .Select(x => x.name)
                        .ToList();
                    foreach (var ver in versions)
                    {
                        using var install = root.OpenSubKey($"{ver}\\InstallPath");
                        var exe = install?.GetValue("ExecutablePath") as string;
                        if (string.IsNullOrEmpty(exe))
                        {
                            var dir = install?.GetValue(null) as string; // InstallPath 默认值 = 安装目录
                            if (!string.IsNullOrEmpty(dir)) exe = Path.Combine(dir!, "python.exe");
                        }
                        if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) return exe;
                    }
                }
                catch { /* 注册表不可用时继续下一种探测 */ }
            }
        }
        return null;
    }

    private static string? FindPythonFromCommonDirs()
    {
        var roots = new List<string>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
            roots.Add(Path.Combine(localAppData, "Programs", "Python"));
        try
        {
            roots.AddRange(Directory.GetDirectories(@"C:\", "Python3*"));
        }
        catch { /* C:\ 不可读时忽略 */ }

        var found = new List<(Version? Version, string Exe)>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            string[] subDirs;
            try { subDirs = Directory.GetDirectories(root, "Python3*"); }
            catch { continue; }
            foreach (var sub in subDirs)
            {
                var exe = Path.Combine(sub, "python.exe");
                if (File.Exists(exe)) found.Add((ParsePythonDirVersion(sub), exe));
            }
        }
        return found.OrderByDescending(x => x.Version).Select(x => x.Exe).FirstOrDefault();
    }

    /// <summary>Python313 → 3.13；无法解析返回 null（排在最后）。</summary>
    private static Version? ParsePythonDirVersion(string dir)
    {
        var name = Path.GetFileName(dir);
        var digits = name.StartsWith("Python") ? name["Python".Length..] : "";
        if (digits.Length >= 2
            && int.TryParse(digits[..1], out var major)
            && int.TryParse(digits[1..], out var minor))
            return new Version(major, minor);
        return null;
    }

    private static string? FindPythonFromPyLauncher()
    {
        var launcher = WhereExecutable("py.exe");
        if (launcher == null)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var guess = Path.Combine(localAppData, "Programs", "Python", "Launcher", "py.exe");
            if (File.Exists(guess)) launcher = guess;
        }
        if (launcher == null) return null;
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = launcher,
                Arguments = "-3 -c \"import sys; print(sys.executable)\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p == null) return null;
            using (p)
            {
                // 先读完两个管道再等退出，避免大输出时互相阻塞
                var stdoutTask = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(4000))
                {
                    try { p.Kill(true); } catch { /* ignore */ }
                    return null;
                }
                var s = stdoutTask.GetAwaiter().GetResult().Trim();
                return !string.IsNullOrEmpty(s) && File.Exists(s) ? s : null;
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private static string? FindPythonFromPath()
    {
        // where.exe 只查找不执行，不会触发 Microsoft Store 的 python 占位 stub
        var hits = WhereExecutableAll("python.exe");
        foreach (var path in hits)
        {
            if (path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>用 where.exe 在 PATH 中查找可执行文件，返回首个存在的结果。</summary>
    private static string? WhereExecutable(string exeName)
        => WhereExecutableAll(exeName).FirstOrDefault(File.Exists);

    private static List<string> WhereExecutableAll(string exeName)
    {
        var result = new List<string>();
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = exeName,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p == null) return result;
            using (p)
            {
                // 先读完输出再等退出：反过来可能在管道写满时与子进程互相等待
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (var raw in output.Split(new[] { '\r', '\n' },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    var path = raw.Trim();
                    if (!string.IsNullOrEmpty(path)) result.Add(path);
                }
            }
        }
        catch { /* ignore */ }
        return result;
    }
}
