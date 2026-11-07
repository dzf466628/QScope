// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 定位三类随程序分发的资源目录：Python 探针、MCP 服务端、设计参考库。
/// 三者位置不同、生命周期不同（探针随 PyQt 包、MCP 在宿主 agent、设计库是可选资源），
/// 必须分开找——共用一个入口就是设计参考窗口卡死那次教训。
/// </summary>
public static class AgentLocator
{
    /// <summary>
    /// 找 Python 探针目录（含 sitecustomize.py）。
    /// 顺序：先看 plugins 里的包自带探针，再向 exe 上层的 agent 回退（开发态）。
    /// </summary>
    public static string? LocateAgentDir()
    {
        string? fromPack = LocateProbeInPacks(AppContext.BaseDirectory);
        if (fromPack != null) return fromPack;

        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "agent", "sitecustomize.py");
            if (System.IO.File.Exists(candidate))
                return System.IO.Path.Combine(dir.FullName, "agent");
        }
        return null;
    }

    /// <summary>
    /// 设计参考库目录。优先找可选资源包 "plugins\*\design-md"，
    /// 再回退到宿主的 "agent\design-md"（开发态）。
    /// </summary>
    public static string? LocateDesignDir(string? baseDir = null)
    {
        try
        {
            string plugins = System.IO.Path.Combine(baseDir ?? AppContext.BaseDirectory, "plugins");
            if (System.IO.Directory.Exists(plugins))
            {
                foreach (string packDir in System.IO.Directory.GetDirectories(plugins))
                {
                    string candidate = System.IO.Path.Combine(packDir, "design-md", "index.json");
                    if (System.IO.File.Exists(candidate))
                        return System.IO.Path.Combine(packDir, "design-md");
                }
            }
        }
        catch { }

        var dir = new System.IO.DirectoryInfo(baseDir ?? AppContext.BaseDirectory);
        for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "agent", "design-md", "index.json");
            if (System.IO.File.Exists(candidate))
                return System.IO.Path.Combine(dir.FullName, "agent", "design-md");
        }
        return null;
    }

    /// <summary>MCP 服务端目录：宿主 `agent\mcp_server.py`（与探针目录不是同一个，必须分开找）。</summary>
    public static string? LocateMcpDir()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "agent", "mcp_server.py");
            if (System.IO.File.Exists(candidate))
                return System.IO.Path.Combine(dir.FullName, "agent");
        }
        return null;
    }

    private static string? LocateProbeInPacks(string baseDir)
    {
        try
        {
            string plugins = System.IO.Path.Combine(baseDir, "plugins");
            if (!System.IO.Directory.Exists(plugins)) return null;
            foreach (string packDir in System.IO.Directory.GetDirectories(plugins))
            {
                string candidate = System.IO.Path.Combine(packDir, "agent", "sitecustomize.py");
                if (System.IO.File.Exists(candidate))
                    return System.IO.Path.Combine(packDir, "agent");
            }
        }
        catch { }
        return null;
    }
}
