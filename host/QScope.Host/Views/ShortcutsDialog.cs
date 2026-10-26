using System.Windows;
using System.Windows.Controls;

namespace QScope.Host.Views;

/// <summary>
/// 快捷键一览。只列**真的实现了**的键——菜单里写了自己不响应的快捷键，
/// 比不写更让人恼火（写之前逐个在 MainWindow 里核过）。
/// </summary>
public static class ShortcutsDialog
{
    public static void Show(Window? owner) => Build(owner).ShowDialog();

    /// <summary>
    /// 只构建窗口、不显示：给离屏渲染验证用（ui-smoke 会把每个窗口
    /// 渲成图片自查，避免又出现"看着没问题其实排版崩了"）。
    /// </summary>
    public static Window Build(Window? owner)
    {
        var body = new StackPanel { Width = 420 };

        body.Children.Add(new TextBlock
        {
            Text = "这些键在窗口内任何位置都有效（正在属性面板的输入框里打字时，"
                 + "Ctrl+Z 交给输入框自己，不会抢）。",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        body.Children.Add(ModalShell.Section("全局"));
        body.Children.Add(ModalShell.Row("Ctrl + Z", "撤销上一条改动（网页模式单步撤销 / PyQt 模式快照回放）"));
        body.Children.Add(ModalShell.Row("F5", "重新抓取元素树"));
        body.Children.Add(ModalShell.Row("Ctrl + P", "进入 / 退出拾取元素"));

        body.Children.Add(ModalShell.Section("属性面板"));
        body.Children.Add(ModalShell.Row("Enter", "提交当前输入框的修改"));
        body.Children.Add(ModalShell.Row("Ctrl + Enter", "在 QSS 文本框里应用样式表"));
        body.Children.Add(ModalShell.Row("鼠标停顿", "文字类输入停顿约 300ms 自动提交，不用按回车"));
        body.Children.Add(ModalShell.Row("▲ / ▼", "数值框上下微调，按住可连续"));

        body.Children.Add(ModalShell.Section("窗口"));
        body.Children.Add(ModalShell.Row("Esc", "关闭当前弹窗 / 退出拾取"));

        body.Children.Add(ModalShell.Buttons(("关闭", true, () => CloseCurrent(body))));

        var win = ModalShell.Create(owner, "快捷键一览", 480, body);
        return win;
    }

    private static void CloseCurrent(DependencyObject node)
    {
        if (Window.GetWindow(node) is { } w) w.Close();
    }
}
