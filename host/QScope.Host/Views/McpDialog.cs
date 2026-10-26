using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QScope.Host.Views;

/// <summary>
/// MCP 接入窗口。功能与行为对齐 dudu-craft 的 mcp_settings_dialog 口径：
/// 开关（即时保存）+ 启动命令 + 客户端配置 + 工具清单。
///
/// 与 skill 版的差异只有一处：**测试连接按钮没做**——QScope 的 MCP 服务端还没实现，
/// 做一个必然失败的测试按钮比没有更糟。窗口里用警示条把这件事说在明处。
/// </summary>
public static class McpDialog
{
    private const string ServerName = "qscope";
    private const string CommandLine = "QScope.exe --mcp";

    /// <summary>规划中的工具。等 server 实现后，这里就是 TOOLS 注册表的展示来源。</summary>
    private static readonly (string Name, string Desc)[] Tools =
    {
        ("get_tree ✅", "控件树摘要（可按类名 / 文字过滤；full=true 全量）"),
        ("get_node ✅", "读某个控件的全部属性与源码位置"),
        ("find_nodes ✅", "按类名 / 文字 / objectName 搜索节点"),
        ("get_meta ✅", "快照元信息：exportedAt、窗口数、节点数"),
        ("screenshot ✅", "对指定控件截屏，直接返回 PNG 图片（100% 缩放最准；高 DPI 下可能偏移）"),
        ("set_property ✅", "改一个属性（仅 PyQt 模式，实时生效并记入改动历史）"),
        ("save_patch ✅", "触发保存流程回写源码（如弹确认窗请点确认）"),
        ("undo ✅", "撤销上一条改动"),
        ("reload ✅", "重新抓取元素树 / 刷新网页"),
        ("start_app ✅", "启动并注入目标程序"),
        ("stop_app ✅", "停止目标程序"),
        ("open_in_editor ✅", "在 VSCode 中打开节点的源码位置"),
    };

    private static string ConfigText =>
        """
{
  "mcpServers": {
    "qscope": {
      "command": "python",
      "args": ["C:////QScope////agent////mcp_server.py"]
    }
  }
}
""";

    public static void Show(Window? owner) => Build(owner).ShowDialog();

    /// <summary>只构建不显示：给离屏渲染验证用（ui-smoke 会渲染每个窗口自查排版）。</summary>
    public static Window Build(Window? owner)
    {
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

        // ---- 现状警示 ----
        body.Children.Add(ModalShell.Section("当前状态"));
        body.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xB0, 0x20)),
            BorderBrush = ModalShell.Res("WarnBrush", "#FFB020"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new TextBlock
            {
                Text = "✅ 12 个工具已实现：读取（get_tree / get_node / find_nodes / get_meta）、"
                     + "修改（set_property，仅 PyQt）、截屏（screenshot）、回写（save_patch，"
                     + "如弹确认窗需要你点确认）、控制（undo / reload / start_app / stop_app /"
                     + " open_in_editor）。",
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
        enableCheck.Click += (_, _) =>
        {
            // 即时保存：读当前盘上的配置再改，避免拿会话开始时的旧副本覆盖别人的改动
            var cfg = Services.AppSettings.Load();
            cfg.McpEnabled = enableCheck.IsChecked == true;
            cfg.Save();
        };
        body.Children.Add(enableCheck);
        body.Children.Add(new TextBlock
        {
            Text = "总开关存在本机 settings.json。关掉后主壳不再导出树快照，MCP 客户端就读不到新数据。",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });

        // ---- 启动命令 ----
        body.Children.Add(ModalShell.Section("启动命令"));
        body.Children.Add(ModalShell.Mono(CommandLine));
        body.Children.Add(new TextBlock
        {
            Text = "MCP 走标准 stdio：客户端以这条命令拉起本工具并保持常驻，本工具不监听端口。",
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
        body.Children.Add(ModalShell.Section("客户端配置（Claude Desktop / Cursor）"));
        body.Children.Add(ModalShell.Mono(ConfigText));

        var panel = new StackPanel();
        panel.Children.Add(body);
        panel.Children.Add(ModalShell.Buttons(
            ("复制配置", false, () =>
            {
                try { Clipboard.SetText(ConfigText); } catch { /* 剪贴板被占用时静默 */ }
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
