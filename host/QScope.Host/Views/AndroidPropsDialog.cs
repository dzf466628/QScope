// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 「改属性」窗口：把控件映射回布局 XML，改属性并**写回源码**。
///
/// 这条路的能力边界要说清楚（界面上也写着）：
///   · 能改的只有**布局文件里声明的属性**。代码里 `tv.setTextSize(18)` 设的不在这里，
///     改 XML 也会被代码覆盖——所以检测到"XML 里没有、源码里可能有"时不假装能改。
///   · 改完要**重新构建 + 安装**才生效（我们没有应用内 agent，不能运行时改）。
///     循环十几秒到几十秒，比 PyQt 的"立刻看到"慢，但改的是真源码。
///
/// 两道闸门，宁可拒绝也不写坏：
///   1. 改完用 XDocument.Parse 校验，不合法直接拒绝写盘；
///   2. 写盘前把原文件备份到 %TEMP%\QScope\android-backup\，并显示路径。
/// </summary>
public static class AndroidPropsDialog
{
    /// <summary>暴露给编辑的常用属性。顺序按使用者关注度排，不按字母。</summary>
    private static readonly string[] EditableAttrs =
    {
        "android:text",
        "android:textSize",
        "android:textColor",
        "android:textStyle",
        "android:background",
        "android:padding",
        "android:layout_marginTop",
        "android:visibility",
        "android:enabled",
        "android:alpha",
    };

    public static void Show(Window? owner, string elementId, AndroidLayoutIndex? index,
                            string? adb, string? serial)
        => Build(owner, elementId, index, adb, serial).ShowDialog();

    /// <summary>只构建不显示：离屏渲染验证用。</summary>
    public static Window Build(Window? owner, string elementId, AndroidLayoutIndex? index,
                               string? adb, string? serial)
    {
        var body = new StackPanel { Width = 540 };
        var dim = ModalShell.Res("TextDimBrush", "#C9C9D4");
        var text = ModalShell.Res("TextBrush", "#FFFFFF");
        var warn = ModalShell.Res("WarnBrush", "#FFB020");

        var matches = index?.Find(elementId).ToList() ?? new List<LayoutMatch>();
        var editors = new Dictionary<string, TextBox>();
        string? currentFile = matches.Count > 0 ? matches[0].File : null;
        string originalText = "";

        body.Children.Add(new TextBlock
        {
            Text = "改的是布局 XML 里的属性，保存后需要「重新构建并安装」才会在手机上生效。"
                 + "代码里动态设置的属性不在此列——改 XML 会被代码覆盖。",
            Foreground = dim,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        // ---- 定位 ----
        body.Children.Add(ModalShell.Section("定位"));
        if (matches.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = $"⚠ 布局里找不到 id 为 {elementId} 的元素。可能是代码里 new 出来的控件"
                     + "（没有 XML 定义），或者工程目录没选对。",
                Foreground = warn,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            if (matches.Count > 1)
            {
                body.Children.Add(new TextBlock
                {
                    Text = $"这个 id 在 {matches.Count} 个布局里都有，先选一个（多屏/横竖屏常见）：",
                    Foreground = dim,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 4),
                });
            }
            var picker = new ComboBox { Height = 28, FontSize = 12 };
            foreach (var m in matches) picker.Items.Add(m.Display);
            picker.SelectedIndex = 0;
            body.Children.Add(picker);

            var pathText = new TextBlock
            {
                Text = currentFile ?? "",
                Foreground = dim,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            };
            body.Children.Add(pathText);

            // ---- 属性表 ----
            body.Children.Add(ModalShell.Section("属性（留空 = 删除该属性）"));
            var grid = new StackPanel();
            foreach (string attr in EditableAttrs)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var label = new TextBlock
                {
                    Text = attr.Replace("android:", ""),
                    Width = 132,
                    Foreground = dim,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(label, Dock.Left);
                var box = new TextBox
                {
                    Height = 26,
                    Padding = new Thickness(5, 2, 5, 2),
                    Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x38)),
                    Foreground = text,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x66)),
                    BorderThickness = new Thickness(1),
                    FontSize = 12,
                };
                editors[attr] = box;
                row.Children.Add(label);
                row.Children.Add(box);
                grid.Children.Add(row);
            }
            body.Children.Add(grid);

            void LoadFile(string file)
            {
                currentFile = file;
                pathText.Text = file;
                try { originalText = File.ReadAllText(file); }
                catch (Exception ex)
                {
                    pathText.Text = file + "（读取失败：" + ex.Message + "）";
                    originalText = "";
                }
                foreach (var (attr, box) in editors)
                {
                    box.Text = AndroidXmlEditor.ReadAttribute(originalText, elementId, attr) ?? "";
                    box.ToolTip = box.Text.Length == 0 ? "XML 里没有这条属性；填值后保存会新增" : null;
                }
            }

            picker.SelectionChanged += (_, _) =>
            {
                int i = picker.SelectedIndex;
                if (i >= 0 && i < matches.Count) LoadFile(matches[i].File);
            };
            LoadFile(currentFile!);

            // ---- 结果 ----
            body.Children.Add(ModalShell.Section("结果"));
            var result = new TextBox
            {
                Height = 72,
                IsReadOnly = true,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = ModalShell.Res("PanelBrush", "#26262C"),
                Foreground = dim,
                BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
                FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
            };
            body.Children.Add(result);
            void Say(string m) { result.AppendText((result.Text.Length > 0 ? "\n" : "") + m); result.ScrollToEnd(); }

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var btnSave = new Button
            {
                Content = "保存到源码",
                MinWidth = 96, Height = 28, Margin = new Thickness(0, 0, 8, 0),
                Style = Application.Current?.TryFindResource("Btn") as Style,
            };
            var btnBuild = new Button
            {
                Content = "重新构建并安装",
                MinWidth = 120, Height = 28,
                Style = Application.Current?.TryFindResource("Btn") as Style,
            };
            btnRow.Children.Add(btnSave);
            btnRow.Children.Add(btnBuild);
            body.Children.Add(btnRow);

            btnSave.Click += (_, _) =>
            {
                if (currentFile == null || originalText.Length == 0) { Say("没有可写的文件。"); return; }

                var changes = new List<XmlAttrChange>();
                foreach (var (attr, box) in editors)
                {
                    string now = box.Text.Trim();
                    string? before = AndroidXmlEditor.ReadAttribute(originalText, elementId, attr);
                    if (now == (before ?? "")) continue;              // 没动
                    changes.Add(new XmlAttrChange { Name = attr, Old = before, New = now.Length == 0 ? null : now });
                }
                if (changes.Count == 0) { Say("没有改动。"); return; }

                var (ok, newText, messages) = AndroidXmlEditor.ApplyAll(originalText, elementId, changes);
                foreach (string m in messages) Say(m);
                if (!ok) { Say("已中止，文件未改动。"); return; }

                // 闸门 1：改完必须仍是合法 XML，否则拒写
                try { XDocument.Parse(newText); }
                catch (Exception ex)
                {
                    Say("改完的 XML 不合法，已拒绝写入：" + ex.Message);
                    return;
                }

                // 闸门 2：先备份再写
                try
                {
                    string backupDir = Path.Combine(Path.GetTempPath(), "QScope", "android-backup");
                    Directory.CreateDirectory(backupDir);
                    string backup = Path.Combine(backupDir,
                        $"{DateTime.Now:yyyyMMdd_HHmmss}_{Path.GetFileName(currentFile)}");
                    File.WriteAllText(backup, originalText);
                    File.WriteAllText(currentFile, newText);
                    originalText = newText;
                    Say($"已写入 {Path.GetFileName(currentFile)}（备份：{backup}）");
                    Say("下一步：点「重新构建并安装」，或在 Android Studio 里 Run。");
                }
                catch (Exception ex)
                {
                    Say("写盘失败：" + ex.Message);
                }
            };

            btnBuild.Click += async (_, _) =>
            {
                if (adb == null) { Say("没找到 adb，无法安装。"); return; }
                btnSave.IsEnabled = false;
                btnBuild.IsEnabled = false;
                Say("正在构建（首次可能要几分钟）…");
                string root = index?.ProjectRoot ?? "";
                if (root.Length == 0) { Say("没有工程目录，无法构建。"); return; }
                try
                {
                    var (ok, output) = await Task.Run(() => AndroidBuild.Build(root));
                    Say(ok ? "构建成功。" : "构建失败：\n" + output);
                    if (!ok) return;

                    string? apk = AndroidBuild.FindApk(root);
                    if (apk == null) { Say("构建成功但没找到 APK 产物。"); return; }
                    Say("APK：" + apk);

                    var (installed, msg) = await Task.Run(() => AndroidUiDump.Install(adb, serial, apk));
                    Say(installed ? "安装成功，切到手机上打开应用后重新「抓取界面」。" : "安装失败：\n" + msg);
                }
                catch (Exception ex)
                {
                    Say("构建/安装异常：" + ex.Message);
                }
                finally
                {
                    btnSave.IsEnabled = true;
                    btnBuild.IsEnabled = true;
                }
            };
        }

        Window? shell = null;
        body.Children.Add(ModalShell.Buttons(("关闭", false, () => shell?.Close())));
        shell = ModalShell.Create(owner, "改属性（写回布局 XML）", 600, body);
        return shell;
    }
}
