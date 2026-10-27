// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;

namespace QScope.Host.Services;

/// <summary>
/// 统一的落盘日志（目前只有崩溃/兜底错误用）。
///
/// 为什么单独抽出来：原先这段逻辑写在 App.xaml.cs 里，弹窗与写日志绑在一起；
/// 现在弹窗改由 ThemedDialog 负责（可能失败、也可能被限流跳过），
/// 日志必须保证一定写进去 —— "用户看不到弹窗时还能把日志发过来"是最后一道追溯手段。
///
/// 分寸：只在 %APPDATA%\QScope\crash.log，超过 1MB 就重写（只留最近的问题，
/// 不无限增长）；写盘失败一律吞掉 —— 记日志本身不能再引发二次异常。
/// </summary>
public static class AppLog
{
    private const long MaxBytes = 1024 * 1024;

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QScope", "crash.log");

    public static void Write(string message)
    {
        try
        {
            var path = LogPath;
            var dir = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length > MaxBytes) File.Delete(path);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n");
        }
        catch { /* 记日志失败不能再抛 */ }
    }

    private static readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    /// <summary>
    /// 记一条"用户可感知、但被兜住"的失败，**同一类只记一次**。
    ///
    /// 约定（README「诊断日志约定」）：`catch` 掉的异常分两种——
    /// · 降级不影响结果（缩略图抓不到、遥测发不出去）→ 静默，注释写清原因即可；
    /// · 会改变用户看到的结果（设置没存上、工程没进库、回写失败）→ **必须留痕**。
    /// 后者一律走这里。否则用户只会说"我明明改了，怎么又变回去了"，
    /// 而我们手上一点线索都没有——这是最费时间的故障类型。
    ///
    /// 只记一次是因为这类失败通常成串出现（磁盘只读、目录被占），
    /// 每次重试都写一行会把日志刷成一片雪花，反而盖住真正的原因。
    /// </summary>
    public static void WarnOnce(string tag, string message)
    {
        lock (_warned)
        {
            if (!_warned.Add(tag)) return;
        }
        Write("[warn] " + message);
    }
}
