// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QScope.Host.Views;

/// <summary>
/// MCP 接入窗口：开关（即时保存）+ 启动命令 + 客户端配置 + 工具清单。
///
/// 这里给出去的每一条都必须是**能直接用的真东西**：启动命令与配置里的解释器、
/// 脚本路径都在运行时按当前安装位置生成，不再写死。早先的版本显示
/// `QScope.exe --mcp`——宿主根本不解析这个参数，用户照抄必然连不上，
/// 而且错在用户看不见的地方（README 又让人来这个窗口复制配置）。
/// 找不到 agent 目录时明确告警，不假装可用。
/// </summary>
public static class McpDialog
{
    private const string ServerName = "qscope";

    /// <summary>16 个工具，全部已实现（与 agent/mcp_server.py 的 HANDLERS 一一对应）。</summary>
    private static readonly (string Name, string Desc)[] Tools =
    {
        ("get_tree ✅", "控件树摘要（可按类名 / 文字过滤；full=true 全量）"),
        ("get_node ✅", "读某个控件的全部属性与源码位置"),
        ("find_nodes ✅", "按类名 / 文字 / objectName 搜索节点"),
        ("get_meta ✅", "快照元信息：exportedAt、窗口数、节点数"),
        ("screenshot ✅", "对指定控件截屏，返回 PNG（探针渲染，与显示缩放无关，窗口被遮挡也能截）"),
        ("set_property ✅", "改一个属性（仅 PyQt 模式，实时生效并记入改动历史）"),
        ("save_patch ✅", "触发保存流程回写源码（会弹确认窗，需你在 QScope 里点确认）"),
        ("undo ✅", "撤销上一条改动"),
        ("reload ✅", "重新抓取元素树 / 刷新网页"),
        ("start_app ✅", "启动并注入目标程序"),
        ("stop_app ✅", "停止目标程序"),
        ("open_in_editor ✅", "在 VSCode 中打开节点的源码位置"),
        ("list_design_systems ✅", "列出随包的 83 个设计系统（10 个分类，含风格与主色）"),
        ("get_design_system ✅", "取某个品牌的完整 DESIGN.md（设计规则 + Do's & Don'ts）"),
        ("android_grab ✅", "抓一次安卓设备当前屏幕（宿主执行 dump，1~2 秒）"),
        ("get_android_tree ✅", "读安卓界面树（只读；无障碍树没有字号/颜色）"),
    };

    /// <summary>解释器展示名：拿不到真实路径时退化成 PATH 里的 python。</summary>
    private static string PythonFor(string? pythonExe)
        => string.IsNullOrWhiteSpace(pythonExe) || !File.Exists(pythonExe) ? "python" : pythonExe;

    /// <summary>服务端脚本路径；agent 目录缺失时给一个人能看懂的占位。</summary>
    private static string ScriptFor(string? agentDir)
        => agentDir == null
            ? @"<QScope 安装目录>\agent\mcp_server.py"
            : Path.Combine(agentDir, "mcp_server.py");

    /// <summary>客户端会真正执行的命令（也是「启动命令」那一行显示的内容）。</summary>
    private static string CommandLineFor(string? agentDir, string? pythonExe)
        => $"\"{PythonFor(pythonExe)}\" \"{ScriptFor(agentDir)}\"";

    /// <summary>Claude Desktop / Cursor 的 mcpServers 配置；路径按实际位置生成并做 JSON 转义。</summary>
    private static string ConfigTextFor(string? agentDir, string? pythonExe)
    {
        var payload = new
        {
            mcpServers = new
            {
                qscope = new
                {
                    command = PythonFor(pythonExe),
                    args = new[] { ScriptFor(agentDir) },
                },
            },
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public static void Show(Window? owner, string? agentDir = null, string? pythonExe = null)
        => Build(owner, agentDir, pythonExe).ShowDialog();

    /// <summary>只构建不显示：给离屏渲染验证用（ui-smoke 会渲染每个窗口自查排版）。</summary>
    public static Window Build(Window? owner, string? agentDir = null, string? pythonExe = null)
    {
        agentDir ??= AgentLocator.LocateMcpDir();
        var settings = Services.AppSettings.Load();
        bool enabled = settings.McpEnabled;

        var body = new StackPanel { Width = 520 };
        var dim = ModalShell.Res("TextDimBrush", "#C9C9D4");
        var text = ModalShell.Res("TextBrush", "#FFFFFF");
        var accent = ModalShell.Res("AccentLightBrush", "#FF7A9A");

        body.Children.Add(new TextBlock
        {
            Text = "MCP（Model Context Protocol）让 Claude Desktop、Cursor 这类客户端把本工具"
                 + "当成一组可调用的能力：读控件树、定位源码、改属性、出截图、回写源码。",
            Foreground = dim,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        });

        // ---- 现状 ----
        body.Children.Add(ModalShell.Section("当前状态"));
        // agent 目录找不到时，下面的命令与配置都是死路：明说，别让用户复制走一条走不通的配置
        string statusText = agentDir == null
            ? "⚠ 未找到 MCP 服务端目录（应位于 QScope 安装目录下的 agent\\），下面的路径不可用。"
              + "请用 start.bat publish 重新生成发布目录，或确认 exe 附近有 agent\\mcp_server.py。"
            : "✅ 17 个工具已实现：读取（get_tree / get_node / find_nodes / get_meta）、"
              + "修改（set_property，仅 PyQt）、截屏（screenshot）、回写（save_patch，"
              + "会弹确认窗）、控制（undo / reload / start_app / stop_app / open_in_editor）、"
              + "设计系统（list_design_systems / get_design_system，把界面改成某种成熟风格）、"
              + "安卓（android_grab / get_android_tree 只读，android_tap 点击——由安卓功能包提供）。";
        body.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xB0, 0x20)),
            BorderBrush = ModalShell.Res(agentDir == null ? "WarnBrush" : "OkBrush",
                                         agentDir == null ? "#FFB020" : "#6BE89E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new TextBlock
            {
                Text = statusText,
                Foreground = text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            },
        });

        // ---- 启用开关（即时保存，照 skill 的 is_enabled/set_enabled 回调口径） ----
        body.Children.Add(ModalShell.Section("启用"));
        var enableCheck = new CheckBox
        {
            Content = "在 MCP 客户端里启用 QScope",
            IsChecked = enabled,
            Foreground = text,
            Cursor = Cursors.Hand,
        };
        // 开关点了但没落盘 = 重启后又变回去。这种事必须当场看得见，
        // 不能只写进文件日志（用户不会去翻）。
        var saveHint = new TextBlock
        {
            Text = "",
            Foreground = (Brush)Application.Current.FindResource("WarnBrush"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        enableCheck.Click += (_, _) =>
        {
            // 即时保存：读当前盘上的配置再改，避免拿会话开始时的旧副本覆盖别人的改动
            var cfg = Services.AppSettings.Load();
            cfg.McpEnabled = enableCheck.IsChecked == true;
            bool ok = cfg.Save();
            saveHint.Text = "⚠ 开关没能写进 settings.json（重启后会回到旧值），详见日志文件";
            saveHint.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        };
        body.Children.Add(enableCheck);
        body.Children.Add(saveHint);
        body.Children.Add(new TextBlock
        {
            Text = "总开关存在本机 settings.json。关掉后主壳不再导出树快照，MCP 客户端就读不到新数据。",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });

        // ---- 启动命令（客户端实际拉起的那条命令，按当前安装位置生成） ----
        body.Children.Add(ModalShell.Section("启动命令"));
        body.Children.Add(ModalShell.Mono(CommandLineFor(agentDir, pythonExe)));
        body.Children.Add(new TextBlock
        {
            Text = "MCP 走标准 stdio：客户端以这条命令拉起服务端并保持常驻，本工具不监听端口。"
                 + "服务端是随包分发的 agent\\mcp_server.py（纯标准库，零第三方依赖）。",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });

        // ---- 工具清单 ----
        body.Children.Add(ModalShell.Section("工具清单"));
        foreach (var (name, desc) in Tools)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            row.Children.Add(new TextBlock
            {
                Text = name,
                Foreground = accent,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                FontSize = 12,
                MinWidth = 110,
            });
            row.Children.Add(new TextBlock
            {
                Text = desc,
                Foreground = text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(row);
        }

        // ---- 客户端配置 ----
        var configText = ConfigTextFor(agentDir, pythonExe);
        body.Children.Add(ModalShell.Section("客户端配置（Claude Desktop / Cursor）"));
        body.Children.Add(ModalShell.Mono(configText));
        body.Children.Add(new TextBlock
        {
            Text = "把这整段加进客户端的 mcpServers 里（路径已按你机器上的实际位置生成）。"
                 + "改完要重启客户端；之后在 QScope 里打开工程并抓一次树，客户端才读得到节点。",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });

        var panel = new StackPanel();
        panel.Children.Add(body);
        panel.Children.Add(ModalShell.Buttons(
            ("复制配置", false, () =>
            {
                try { Clipboard.SetText(configText); } catch { /* 剪贴板被占用时静默 */ }
            }),
            ("关闭", true, () => CloseCurrent(panel))));

        var win = ModalShell.Create(owner, "MCP 接入", 560, panel);
        return win;
    }

    private static void CloseCurrent(DependencyObject node)
    {
        if (Window.GetWindow(node) is { } w) w.Close();
    }
}
