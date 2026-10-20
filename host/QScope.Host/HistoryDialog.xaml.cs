// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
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

        var result = ProjectStore.RevertToDetailed(_entry);
        var recordText = result.HistoryRecorded
            ? "回退前的当前内容已备份，并已记入改动历史，可从最新历史继续恢复。"
            : result.Reverted > 0
                ? "回退前的当前内容已备份；但回退历史未能完整记录，请查看下方提示。"
                : "没有文件被覆盖，源码保持不变。";
        if (result.Errors.Count > 0)
        {
            MessageBox.Show(this,
                $"已回退 {result.Reverted} 个文件（均已先备份当前内容），{result.Errors.Count} 项未完成：\n\n"
                + string.Join("\n", result.Errors.Take(10)) + "\n\n" + recordText,
                "QScope · 回退改动", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            MessageBox.Show(this,
                $"已把 {result.Reverted} 个文件回退到这次改动之前的状态。\n\n"
                + recordText + "\n\n"
                + "如果目标程序正在运行，它内存里还是改动后的状态 —— "
                + "需要重新点【启动注入】才能看到回退后的效果。",
                "QScope · 回退改动", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        DialogResult = result.Reverted > 0;
        Close();
    }
}
