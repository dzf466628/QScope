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
using System.Text;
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

    // ---- 依赖自检（启动前问一次「这个解释器里有没有 PyQt6」）----
    //
    // 为什么要有：选错解释器（比如点了系统 Python，而 PyQt6 装在工程 venv 里）时，
    // 目标程序会在 import 阶段直接崩——用户看到的是窗口一闪、日志里一行 stderr，
    // 很难自己连到「环境装错地方」。提前问一次，把缺什么、装到哪当场说清楚。
    //
    // 为什么缓存：`import PyQt6` 要 0.3~1 秒，不能每次点启动都付一次。
    // 缓存键是 exe 路径 + 修改时间，所以重装/换了解释器会自动重新探。

    private static readonly Dictionary<string, (DateTime Stamp, bool Ok, string Detail)> PyQtProbeCache = new();
    private static readonly object PyQtProbeLock = new();

    /// <summary>
    /// 探测该解释器能否 import PyQt6（QtWidgets 也一并导入，光有 PyQt6 包不够）。
    /// 返回 (是否可用, 说明)。任何异常都收敛成「不可用 + 原因」，不向调用方抛。
    /// </summary>
    private static async Task<(bool Ok, string Detail)> ProbePyQtAsync(string pythonExe)
    {
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(pythonExe); }
        catch { stamp = DateTime.MinValue; }

        lock (PyQtProbeLock)
        {
            if (PyQtProbeCache.TryGetValue(pythonExe, out var hit) && hit.Stamp == stamp)
                return (hit.Ok, hit.Detail);
        }

        var result = await Task.Run(() => ProbePyQtOnce(pythonExe));
        lock (PyQtProbeLock) PyQtProbeCache[pythonExe] = (stamp, result.Ok, result.Detail);
        return result;
    }

    private static (bool Ok, string Detail) ProbePyQtOnce(string pythonExe)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(
                "import sys; from PyQt6.QtCore import QT_VERSION_STR; import PyQt6.QtWidgets; "
                + "print(sys.version.split()[0]); print(QT_VERSION_STR)");

            using var p = Process.Start(psi);
            if (p == null) return (false, "无法启动解释器进程");

            // 先读输出再等退出：反序可能在管道写满时与子进程互等（同 WhereExecutableAll 的注释）
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(8000))
            {
                try { p.Kill(true); } catch { /* 已经退出就不用杀了 */ }
                return (false, "自检超时：8 秒内没有返回（解释器可能卡在启动钩子上）");
            }
            if (p.ExitCode != 0)
            {
                // Python 的 traceback 首行是它回显的源码行（还带个 ^^^ 箭头），
                // 直接取第一行会得到「import sys; from PyQt6...」这种没用的东西。
                // 优先取真正的异常行（ModuleNotFoundError: ...），没有再退回第一行。
                var errLines = stderr.Split('\n')
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0)
                    .ToList();
                string reason = errLines.FirstOrDefault(l => l.Contains("Error:"))
                                ?? errLines.FirstOrDefault()
                                ?? $"import PyQt6 失败（退出码 {p.ExitCode}）";
                return (false, reason);
            }

            var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string pyVer = lines.Length > 0 ? lines[0].Trim() : "?";
            string qtVer = lines.Length > 1 ? lines[1].Trim() : "?";
            return (true, $"Python {pyVer} · Qt {qtVer}");
        }
        catch (Exception e)
        {
            return (false, e.Message);
        }
    }
}
