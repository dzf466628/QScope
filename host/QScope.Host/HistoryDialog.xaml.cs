using System.Windows;
using QScope.Host.Services;

namespace QScope.Host;

/// <summary>
/// 改动详情：像 git show 一样，列出这次保存改了哪些文件的哪些行（旧 → 新），
/// 并提供「回退到这次之前」。
///
/// 为什么把「看差异」和「回退」放在同一个窗口：回退是不可逆的破坏性操作，
/// 用户应当先看清要回退掉什么。分两个入口反而容易让人盲点回退。
/// </summary>
public partial class HistoryDialog : Window
{
    private readonly ChangeEntry _entry;

    public HistoryDialog(ChangeEntry entry)
    {
        InitializeComponent();
        _entry = entry;

        Title = $"改动详情 · {entry.ProjectName}";
        TxtTitle.Text = entry.ProjectName;
        TxtWhen.Text = entry.Time.ToString("yyyy-MM-dd HH:mm:ss");
        TxtSub.Text = $"{entry.SummaryText} · {entry.NoteText}"
                      + (entry.Skipped.Count > 0 ? $" · 当时有 {entry.Skipped.Count} 条未回写" : "");
        FileList.ItemsSource = entry.Files;

        if (!entry.CanRevert)
        {
            BtnRevert.IsEnabled = false;
            BtnRevert.ToolTip = "这次改动没有留下备份，无法回退";
            TxtWarn.Text = "这次改动没有留下备份，无法回退到之前的状态。";
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnRevert_Click(object sender, RoutedEventArgs e)
    {
        var fileList = string.Join("\n", _entry.Files.Select(f => "  · " + f.FileName));
        var r = MessageBox.Show(this,
            $"将把下列文件恢复到 {_entry.Time:yyyy-MM-dd HH:mm} 这次保存**之前**的状态：\n\n"
            + fileList + "\n\n"
            + "注意：这些文件在此之后的改动也会被一起覆盖（不只是在这次之后的手工修改，"
            + "也包括本工具后续几次保存）。\n\n确定要回退吗？",
            "QScope · 回退改动", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (r != MessageBoxResult.OK) return;

        var (ok, errors) = ProjectStore.RevertTo(_entry);
        if (errors.Count > 0)
        {
            MessageBox.Show(this,
                $"已回退 {ok} 个文件，{errors.Count} 个未能回退：\n\n"
                + string.Join("\n", errors.Take(10)),
                "QScope · 回退改动", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            MessageBox.Show(this,
                $"已把 {ok} 个文件回退到这次改动之前的状态。\n\n"
                + "如果目标程序正在运行，它内存里还是改动后的状态 —— "
                + "需要重新点【启动注入】才能看到回退后的效果。",
                "QScope · 回退改动", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        DialogResult = ok > 0;
        Close();
    }
}
