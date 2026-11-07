// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;

namespace QScope.Arch.Html;

/// <summary>
/// 把页面 URL 路径映射为「映射目录」里的相对源文件路径（dev server 会话可写升级，OPT-052）。
///
/// 纯逻辑（WebSmoke 直接链接测试）。规则刻意简单：
/// - "/" 或空 → "index.html"（站点根）
/// - "/a/b.html" → "a/b.html"；URL 编码（%20 等）先解码
/// - 无扩展名的路径（SPA 路由 /about）→ **原样返回**：它可能对应 about.html、
///   前端路由或 API，映射不做猜测——落盘前 WebPatcher 查不到文件会明确 Skipped，
///   猜一个文件名写进去比明确失败更糟。
/// </summary>
public static class PagePathMapper
{
    /// <summary>URL 路径 → 映射目录内相对路径（不含查询串；page 应为 location.pathname）。</summary>
    public static string MapToSource(string page)
    {
        if (string.IsNullOrWhiteSpace(page)) return "index.html";
        try { page = Uri.UnescapeDataString(page); } catch { /* 解不开就按原样处理 */ }
        var p = page.Trim();
        // 防御：pathname 理论上不含查询串，但带上也无妨——query 不是文件名的一部分
        int q = p.IndexOf('?');
        if (q >= 0) p = p[..q];
        if (p.StartsWith("/")) p = p[1..];
        if (p.Length == 0 || p is "/" or "\\") return "index.html";
        return p;
    }

    /// <summary>映射目录 + 相对路径 → 完整源文件路径；目录无效返回 null。</summary>
    public static string? ResolveFull(string? mappedDir, string relative)
    {
        if (string.IsNullOrWhiteSpace(mappedDir)) return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(mappedDir, relative));
            // 映射目录必须是完整路径的前缀（防止 ../ 逃出映射目录——IsSafePath 之外的第二道门）。
            // 前缀比较必须补上目录分隔符：否则映射目录 C://tmp//site 会放行 C://tmp//site2//…
            var dirFull = Path.GetFullPath(mappedDir);
            if (!dirFull.EndsWith(Path.DirectorySeparatorChar))
                dirFull += Path.DirectorySeparatorChar;
            if (!full.StartsWith(dirFull, StringComparison.OrdinalIgnoreCase)) return null;
            return full;
        }
        catch
        {
            return null;
        }
    }
}
