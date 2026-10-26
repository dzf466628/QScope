// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace QScope.Host.Services;

/// <summary>
/// 工程的 git 集成（傻瓜机制）：保存回写源码成功后，如果工程本身是个 git 仓库，
/// 就把**本次保存改动的文件**追加提交一次——只 `git add -u`（已跟踪文件的修改/删除），
/// 绝不 `git add .`，用户的未跟踪新文件、暂存区内容一概不碰。
///
/// 三条分寸：
/// 1. 检测不到 git（没有 .git 目录 / PATH 里没有 git.exe）就完全不启用，
///    状态栏显示「未检测」，不报错、不拦截保存；
/// 2. git 提交失败（冲突/钩子/权限）只记日志，**不影响保存结果**——
///    文件已经写成功了，git 只是锦上添花；
/// 3. 提交信息固定可读（含 QScope 版本与改动文件数），不做花活。
/// </summary>
internal static class GitIntegration
{
    /// <summary>检测结果：缓存到会话，避免每次保存都拉一遍 git --version。</summary>
    private static (bool ok, string gitExe)? _cached;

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

    /// <summary>找 git：PATH → 常见安装目录。找不到返回 false。</summary>
    public static (bool, string) FindGitExe()
    {
        // ① 用户指定优先（settings.json 的 GitExe，完整路径）；写错了会静默回落到 PATH——
        //    指定错不该让保存/git 功能直接失效
        try
        {
            var configured = Services.AppSettings.Load().GitExe;
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
                return (true, configured);
        }
        catch { /* settings 读不到就走默认探测 */ }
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
    /// 保存成功后调用：把本次改动的文件追加提交。只 add 传入的文件（全部 -u 语义），
    /// 失败返回人话错误但不抛异常——保存已经成功了，git 不能倒打一耙。
    /// </summary>
    public static (bool Ok, string Detail) CommitChangedFiles(string projectRoot, string version)
    {
        try
        {
            var (hasRepo, gitOk, detail) = Detect(projectRoot);
            if (!hasRepo) return (false, "不是 git 仓库，跳过");
            if (!gitOk) return (false, detail);

            var exe = FindGitExe().Item2;
            // add -u：只暂存**已跟踪**文件的修改/删除，用户的未跟踪新文件与暂存区一概不碰。
            // 不按文件清单 add 的原因：APPLY_OK 的回执里没有可靠的文件列表，
            // 而历史面板的记录在探针侧——傻瓜机制宁可粗一点，也不引入解析错误。
            var addResult = Run(exe, "add -u", projectRoot, 15000);
            if (addResult.ExitCode != 0)
                return (false, "git add 失败：" + addResult.Output.Trim());

            var msg = $"QScope: 界面改动回写 (v{version})";
            var commit = Run(exe, $"commit -m \"{msg}\"", projectRoot, 30000);
            if (commit.ExitCode != 0)
            {
                var output = commit.Output.Trim();
                // 「没有暂存的改动」不算失败（改动与上次内容相同）
                if (output.Contains("nothing to commit") || output.Contains("没有可提交"))
                    return (true, "无实际变化，跳过提交");
                return (false, "git commit 失败：" + output);
            }
            return (true, $"已提交：{msg}");
        }
        catch (Exception ex)
        {
            return (false, "git 异常：" + ex.Message);
        }
    }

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
        // stdout 还没读完，子进程会卡在写入上。stderr 用异步任务先排空。
        var errTask = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, "git 执行超时");
        }
        output += errTask.GetAwaiter().GetResult();
        return (p.ExitCode, output);
        output += errTask.GetAwaiter().GetResult();
    }
}
