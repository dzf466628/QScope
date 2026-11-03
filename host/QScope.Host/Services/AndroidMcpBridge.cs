// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;

namespace QScope.Host.Services;

/// <summary>
/// 把安卓界面树落成 MCP 能读的快照（`%TEMP%\qscope-mcp\android.json`）。
///
/// 为什么复用文件协议而不是让 MCP 直接调 adb：MCP 服务端是独立的 Python 进程，
/// 它没有 adb 路径、也不知道用户在界面里连的是哪台设备。让宿主（有这些上下文的一方）
/// 负责抓取并落盘，服务端只读结果——和 PyQt 模式的 tree.json 是同一套思路。
///
/// 结构选**扁平 + parent 指针**而不是嵌套：AI 按 id 引用节点比在嵌套 JSON 里
/// 逐层下钻容易得多，也更省 token。
/// </summary>
public static class AndroidMcpBridge
{
    /// <summary>
    /// 测试接缝：把快照目录指到沙箱里。
    /// 不能靠改 TEMP 环境变量——`Path.GetTempPath()` 不一定认运行时改的那个值，
    /// 测试就会写进用户真实的快照（已经踩过一次）。生产代码不设它。
    /// </summary>
    internal static string? DirOverride = null;

    public static string Dir => DirOverride ?? Path.Combine(Path.GetTempPath(), "qscope-mcp");
    public static string SnapshotPath => Path.Combine(Dir, "android.json");

    /// <summary>写入快照，返回节点数。写失败不抛（MCP 是附加能力，不能影响抓取本身）。</summary>
    public static int WriteSnapshot(string? serial, string? package,
                                    IReadOnlyList<AndroidUiNode> roots, string token)
    {
        var nodes = new List<Dictionary<string, object?>>();

        void Walk(AndroidUiNode node, string id, string? parentId)
        {
            nodes.Add(new Dictionary<string, object?>
            {
                ["id"] = id,
                ["parent"] = parentId,
                ["cls"] = node.ShortClass,
                ["text"] = node.Text,
                ["resourceId"] = node.ShortId,
                ["desc"] = node.ContentDesc,
                ["bounds"] = new[] { node.Left, node.Top, node.Right, node.Bottom },
                ["size"] = $"{node.Width}x{node.Height}",
                ["center"] = new[] { node.Left + node.Width / 2, node.Top + node.Height / 2 },
                ["clickable"] = node.Clickable,
                ["enabled"] = node.Enabled,
                ["checked"] = node.Checked,
                ["scrollable"] = node.Scrollable,
                ["password"] = node.Password,
            });
            for (int i = 0; i < node.Children.Count; i++)
                Walk(node.Children[i], $"{id}/{i}", id);
        }

        for (int i = 0; i < roots.Count; i++) Walk(roots[i], i.ToString(), null);

        // 包名优先用调用方给的；没给就从节点里取（每个 node 都带 package 属性）——
        // 否则这个字段永远是空串，AI 看不到"这是哪个应用"。
        string resolvedPackage = !string.IsNullOrWhiteSpace(package)
            ? package!
            : roots.SelectMany(r => r.Walk())
                   .Select(n => n.Package)
                   .FirstOrDefault(p => !string.IsNullOrEmpty(p)) ?? "";

        try
        {
            Directory.CreateDirectory(Dir);
            string tmp = SnapshotPath + ".tmp";
            // 原子写：先写 tmp 再覆盖，避免服务端读到半个文件
            File.WriteAllText(tmp, JsonSerializer.Serialize(new
            {
                mode = "android",
                token,
                exportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                serial = serial ?? "",
                package = resolvedPackage,
                windowCount = roots.Count,
                nodeCount = nodes.Count,
                nodes,
            }, new JsonSerializerOptions { WriteIndented = false }), System.Text.Encoding.UTF8);
            File.Move(tmp, SnapshotPath, overwrite: true);
        }
        catch
        {
            // 磁盘满/权限问题：MCP 读不到就是读不到，但不能让抓取因此失败
        }
        return nodes.Count;
    }
}

/// <summary>
/// 会话令牌：只用于"这条命令是不是本会话发来的"。
/// 宿主和 MCP 服务端共用同一份（通过快照文件传递），
/// 这样安卓模式和 PyQt 模式不会各持一套令牌互相拒绝。
/// </summary>
internal static class McpSession
{
    public static readonly string Token = Guid.NewGuid().ToString("N")[..16];
}
