// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;

namespace QScope.Host.Services;

/// <summary>
/// 残留探针进程的识别判据（纯逻辑，HostSmoke 直接链接测试）。
///
/// 背景：QScope 每次启动都会先清理"上一次没退干净"的目标进程，否则第二次启动会
/// 出现两个探针同时往同一个 stdin/stdout 协议里写。清理分两条路：
///
/// 1. **记录法（主）**：启动成功时把 PID + 启动时刻记进工程记录，下次启动按 PID 精确结束。
///    校验必须包含"启动时刻一致"，否则 PID 被系统复用后会杀掉一个陌生进程。
/// 2. **命令行法（兜底）**：记录丢了（换机器、记录被清、手工启动过）时按命令行找。
///    匹配**必须不区分大小写**：Windows 路径大小写不敏感，而工程记录里的路径大小写
///    未必与启动时一致 —— 旧的 `CommandLine.Contains(workdir)` 就是栽在这里。
/// </summary>
public static class ProbeCleanup
{
    /// <summary>
    /// 可执行文件名是否是 python 解释器（python.exe / pythonw.exe / python3.13.exe…）。
    /// 名字前缀判断，避免把同目录下其它可执行文件当成目标进程。
    /// </summary>
    public static bool IsPythonName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string bare = Path.GetFileNameWithoutExtension(name);
        return bare.StartsWith("python", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 命令行是否指向"同一工程的入口"。
    ///
    /// 命中条件：命令行含入口文件名，且**工程路径命中**；或者入口名命中、
    /// 解释器位于**工程目录之内**（venv / 工程自带解释器）。
    ///
    /// 为什么解释器这条必须限定在工程目录内：`C:\Python311\python.exe` 这种全局解释器
    /// 是同一台机器上所有 Python 工程共用的。只凭"命令行含同一个解释器 + 入口都叫 main.py"
    /// 就认定同工程，会把用户另一个正在跑的 main.py 一起杀掉（未保存数据直接没了）。
    /// 早先的实现就是这条不设限的兜底。现在：全局解释器 + 不同工程目录 → 一律不动，
    /// 宁可留一个残留进程让用户手动关。
    /// </summary>
    public static bool CommandLineMatches(string? commandLine, string? workdir, string? entryName, string? pythonExe)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        if (string.IsNullOrWhiteSpace(entryName)) return false;
        if (!commandLine.Contains(entryName, StringComparison.OrdinalIgnoreCase)) return false;

        string wd = (workdir ?? "").TrimEnd('\\', '/');
        bool hasWorkdir = !string.IsNullOrWhiteSpace(wd);
        if (hasWorkdir && commandLine.Contains(wd, StringComparison.OrdinalIgnoreCase))
            return true;

        // 相对入口启动（命令行里只有 main.py）时，解释器路径是剩下的唯一线索。
        // 但只有解释器**装在工程目录里**才算强标识（venv 的典型布局）。
        if (!hasWorkdir || string.IsNullOrWhiteSpace(pythonExe)) return false;
        return pythonExe.StartsWith(wd + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && commandLine.Contains(pythonExe, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 记录里的 PID 是否**还是**上次我们启动的那个进程。
    ///
    /// 双重校验：进程名仍像 python + 启动时刻与记录一致（容差 2 秒，覆盖计时精度差异）。
    /// 任一不符就当作"PID 已被复用"，**绝不结束** —— 宁可留一个残留进程让用户手动关，
    /// 也不能杀掉一个碰巧复用了该 PID 的无关进程。
    /// </summary>
    public static bool IsSameRecordedProcess(string? processName, DateTime? actualStart, DateTime? recordedStart)
    {
        if (!IsPythonName(processName)) return false;
        if (recordedStart is not { } recorded || actualStart is not { } actual) return false;
        return Math.Abs((actual - recorded).TotalSeconds) <= 2;
    }
}
