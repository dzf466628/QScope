// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace QScope.Host.Services;

/// <summary>
/// 工程的 git 集成（傻瓜机制）：保存回写源码成功后，如果工程本身是个 git 仓库，
/// 就把**本次保存改动的那些文件**提交一次。
///
/// 四条分寸：
/// 1. **默认不启用**，由「工具 → 保存后自动提交到 git」显式打开。
///    往用户的版本历史里写 commit 是"用户没要求就别做"的动作，不能替他决定。
/// 2. 只提交调用方给的文件清单（`git commit -- &lt;paths&gt;` 带 pathspec）：
///    用户暂存区里别的改动、工作区里别的改动一概不碰。
///    早先的实现用 `git add -u` 整仓暂存，会把用户正在写的业务代码一起提交，
///    提交信息还写着"界面改动回写"——那是错的。
/// 3. 检测不到 git（没有 .git 目录 / PATH 里没有 git.exe）就完全不启用，
///    不报错、不拦截保存。
/// 4. git 提交失败（冲突/钩子/权限）只记日志，**不影响保存结果**——
///    文件已经写成功了，git 只是锦上添花。
/// </summary>
internal static class GitIntegration
{
    /// <summary>
    /// git 可执行文件的解析结果缓存。键是用户配置的 GitExe：配置一改就重新探测。
    /// 缓存的是"找 git"这一步（两次 where + 可能几次 File.Exists），
    /// 不是"有没有仓库"——仓库状态每次都要现查（用户可能刚 init）。
    /// </summary>
    private static (string Configured, bool Ok, string Exe)? _cached;

    /// <summary>
    /// 检测工程是否具备自动提交条件：目录里有 .git，且能找到可用的 git 可执行文件。
    /// </summary>
    public static (bool HasRepo, bool GitAvailable, string Detail) Detect(string projectRoot)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
                return (false, false, "工程目录不存在");
            if (!Directory.Exists(Path.Combine(projectRoot, ".git")))
                return (false, false, "工程不是 git 仓库");

            var (found, exe) = FindGitExe();
            if (!found) return (true, false, "检测到 git 仓库，但没找到 git 可执行文件");

            var ver = Run(exe, "--version", projectRoot, 5000);
            return ver.ExitCode == 0
                ? (true, true, ver.Output.Trim())
                : (true, false, "git 无法执行：" + ver.Output.Trim());
        }
        catch (Exception ex)
        {
            return (false, false, "检测异常：" + ex.Message);
        }
    }

    /// <summary>找 git：用户指定 → PATH → 常见安装目录。找不到返回 false。</summary>
    public static (bool, string) FindGitExe()
    {
        string configured = "";
        try { configured = AppSettings.Load().GitExe ?? ""; } catch { /* settings 读不到就走默认探测 */ }

        if (_cached is { } hit && string.Equals(hit.Configured, configured, StringComparison.Ordinal))
            return (hit.Ok, hit.Exe);

        var (ok, exe) = FindGitExeUncached(configured);
        _cached = (configured, ok, exe);
        return (ok, exe);
    }

    private static (bool, string) FindGitExeUncached(string configured)
    {
        // ① 用户指定优先（settings.json 的 GitExe，完整路径）；写错了会静默回落到 PATH——
        //    指定错不该让保存/git 功能直接失效
        try
        {
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
                return (true, configured);
        }
        catch { /* 访问被拒就继续往下探 */ }

        foreach (var name in new[] { "git.exe", "git" })
        {
            try
            {
                var psi = new ProcessStartInfo("where", name)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                };
                using var p = Process.Start(psi);
                if (p == null) continue;
                var line = p.StandardOutput.ReadLine();
                p.WaitForExit(3000);
                if (!string.IsNullOrWhiteSpace(line) && File.Exists(line.Trim()))
                    return (true, line.Trim());
            }
            catch { /* where 不可用就试固定路径 */ }
        }
        foreach (var dir in new[]
                 {
                     @"C:\Program Files\Git\cmd",
                     @"C:\Program Files (x86)\Git\cmd",
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd"),
                 })
        {
            var exe = Path.Combine(dir, "git.exe");
            if (File.Exists(exe)) return (true, exe);
        }
        return (false, "");
    }

    /// <summary>
    /// 保存成功后调用：把本次改动的文件追加提交。
    ///
    /// <paramref name="files"/> 非空时只提交这些文件（`git commit -- &lt;paths&gt;` 带 pathspec，
    /// 连用户暂存区里的其它内容都不会被带走）；为空时退回 `add -u` 的粗粒度行为，
    /// 仅供测试与手工调用，宿主正常路径永远传清单。
    /// 失败返回人话错误但不抛异常——保存已经成功了，git 不能倒打一耙。
    /// </summary>
    public static (bool Ok, string Detail) CommitChangedFiles(
        string projectRoot, string version, IReadOnlyList<string>? files = null)
    {
        try
        {
            var (hasRepo, gitOk, detail) = Detect(projectRoot);
            if (!hasRepo) return (false, "不是 git 仓库，跳过");
            if (!gitOk) return (false, detail);

            var exe = FindGitExe().Item2;
            var msg = $"QScope: 界面改动回写 (v{version})";

            var paths = RelativePaths(projectRoot, files);
            if (files is { Count: > 0 } && paths.Count == 0)
                return (false, "改动文件不在该仓库内，跳过提交");

            // 有清单：add + commit 都带 pathspec，只动这几个文件
            // 无清单：add -u 后普通 commit（粗粒度，仅测试/手工场景）
            string addArgs = paths.Count > 0 ? "add -- " + QuoteAll(paths) : "add -u";
            var addResult = Run(exe, addArgs, projectRoot, 15000);
            if (addResult.ExitCode != 0)
                return (false, "git add 失败：" + addResult.Output.Trim());

            string commitArgs = $"commit -m {QuoteOne(msg)}"
                                 + (paths.Count > 0 ? " -- " + QuoteAll(paths) : "");
            var commit = Run(exe, commitArgs, projectRoot, 30000);
            if (commit.ExitCode != 0)
            {
                var output = commit.Output.Trim();
                // 「没有暂存的改动」不算失败（改动与上次内容相同）
                if (output.Contains("nothing to commit") || output.Contains("没有可提交")
                    || output.Contains("no changes added to commit"))
                    return (true, "无实际变化，跳过提交");
                return (false, "git commit 失败：" + output);
            }
            var scope = paths.Count > 0 ? $"{paths.Count} 个文件" : "已跟踪的改动";
            return (true, $"已提交（{scope}）：{msg}");
        }
        catch (Exception ex)
        {
            return (false, "git 异常：" + ex.Message);
        }
    }

    /// <summary>绝对路径 → 仓库内相对路径（正斜杠）。不在仓库内的丢弃。</summary>
    private static List<string> RelativePaths(string projectRoot, IReadOnlyList<string>? files)
    {
        var result = new List<string>();
        if (files == null) return result;
        string root = Path.GetFullPath(projectRoot);
        foreach (var f in files)
        {
            if (string.IsNullOrWhiteSpace(f)) continue;
            try
            {
                var rel = Path.GetRelativePath(root, Path.GetFullPath(f));
                if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) continue;
                result.Add(rel.Replace('\\', '/'));
            }
            catch { /* 路径畸形就跳过这一个 */ }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string QuoteOne(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    private static string QuoteAll(IEnumerable<string> items) => string.Join(" ", items.Select(QuoteOne));

    private static (int ExitCode, string Output) Run(string exe, string args, string cwd, int timeoutMs)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi);
        if (p == null) return (-1, "无法启动 git 进程");
        // 经典死锁规避：stdout/stderr 顺序 ReadToEnd 时，若 stderr 缓冲先塞满而
        // stdout 还没读完，子进程会卡在写入上。两个都先起异步读，再等退出。
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        bool exited = p.WaitForExit(timeoutMs);
        if (!exited)
        {
            try { p.Kill(true); } catch { /* 进程已经自己退了：杀不到不算错误 */ }
            return (-1, "git 执行超时");
        }
        // git 的错误几乎全部写 stderr。这里必须拼进来再返回——
        // 早先的实现把这一行写在了 return 之后，等于所有失败诊断恒为空。
        string output = outTask.GetAwaiter().GetResult() + errTask.GetAwaiter().GetResult();
        return (p.ExitCode, output);
    }
}
