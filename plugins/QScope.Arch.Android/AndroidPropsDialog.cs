// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;

using LayoutMatch = QScope.Sdk.AndroidLayoutMatch;

namespace QScope.Arch.Android;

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
        bool hasBom = false;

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

            // 撤销按钮要提前声明：LoadFile 里要同步它的可用状态。
            // undoArmed：撤销撞上外部修改时的二次确认——第一次只提示，再点一次才执行
            var btnUndo = new Button
            {
                Content = "撤销上一次",
                MinWidth = 104, Height = 28,
                Style = Application.Current?.TryFindResource("Btn") as Style,
                IsEnabled = AndroidHistory.CanUndo,
            };
            bool undoArmed = false;

            void LoadFile(string file)
            {
                currentFile = file;
                pathText.Text = file;
                // 用带 BOM 感知的读法：写回时要按原样还原，不能把 BOM 弄丢
                var read = AndroidXmlEditor.ReadFile(file);
                hasBom = read.HasBom;
                if (!read.Ok)
                {
                    pathText.Text = file + "（" + read.Message + "）";
                    originalText = "";
                }
                else
                {
                    originalText = read.Text;
                }
                foreach (var (attr, box) in editors)
                {
                    box.Text = AndroidXmlEditor.ReadAttribute(originalText, elementId, attr) ?? "";
                    box.ToolTip = box.Text.Length == 0 ? "XML 里没有这条属性；填值后保存会新增" : null;
                }
                btnUndo.IsEnabled = AndroidHistory.CanUndo;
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

            // 打开窗口时把本次运行的改动摘要摆出来：用户改了好几个控件之后，
            // 需要知道"我到底动过什么"，以及撤销按下去会回退哪一条。
            if (AndroidHistory.Changes.Count > 0)
            {
                Say($"本次运行已改 {AndroidHistory.Changes.Count} 条，可随时「撤销上一次」。最近：");
                foreach (string line in AndroidHistory.RecentDescriptions(3)) Say("· " + line);
            }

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
                MinWidth = 120, Height = 28, Margin = new Thickness(0, 0, 8, 0),
                Style = Application.Current?.TryFindResource("Btn") as Style,
            };
            // 撤销：把最后一条改动改回旧值。注意是改那一条属性，不是整文件回滚——
            // 同一文件可能先后改过好几个属性，整文件回滚会把后面的也抹掉。
            btnRow.Children.Add(btnSave);
            btnRow.Children.Add(btnBuild);
            btnRow.Children.Add(btnUndo);
            body.Children.Add(btnRow);

            btnUndo.Click += (_, _) =>
            {
                var (uok, umsg, needConfirm) = AndroidHistory.UndoLast(undoArmed);
                Say(umsg);
                // 第一次点击若发现文件被外部改过，只提示；再点一次才是确认执行
                undoArmed = needConfirm;
                if (uok)
                {
                    undoArmed = false;
                    // 撤销后把输入框同步成文件里的真实值，否则界面还显示着"撤销前"的内容
                    if (currentFile != null) LoadFile(currentFile);
                }
                btnUndo.IsEnabled = AndroidHistory.CanUndo;
            };

            btnSave.Click += (_, _) =>
            {
                if (currentFile == null || originalText.Length == 0) { Say("没有可写的文件。"); return; }
                undoArmed = false;   // 保存之后，之前挂起的"撤销确认"作废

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

                // 闸门 1：只在"我们把原本合法的文件改坏了"时才拒写。
                // 用 XDocument.Parse 直接判会误伤：`xmlns:android` 声明在父布局里的
                // 片段（<merge> 被 include 的写法）单独解析必然报 undeclared prefix。
                if (!AndroidXmlEditor.SafeToWrite(originalText, newText))
                {
                    Say("改完的 XML 不合法，已拒绝写入（原文件没有被改动）。");
                    return;
                }

                // 闸门 2：先备份再写
                try
                {
                    string backupDir = Path.Combine(Path.GetTempPath(), "QScope", "android-backup");
                    Directory.CreateDirectory(backupDir);
                    string backup = Path.Combine(backupDir,
                        $"{DateTime.Now:yyyyMMdd_HHmmss}_{Path.GetFileName(currentFile)}");
                    // 备份用 File.Copy 而不是写字符串：要的是**逐字节原样**，
                    // 顺带把 BOM 和原始换行一起留住
                    File.Copy(currentFile, backup, overwrite: true);

                    var write = AndroidXmlEditor.WriteFile(currentFile, newText, hasBom);
                    if (!write.Ok) { Say(write.Message); return; }
                    originalText = newText;

                    // 记进会话历史，供「撤销上一次」用
                    foreach (var change in changes)
                    {
                        AndroidHistory.Record(new AndroidChange
                        {
                            File = currentFile,
                            ElementId = elementId,
                            Attr = change.Name,
                            Old = change.Old,
                            New = change.New,
                        });
                    }
                    btnUndo.IsEnabled = AndroidHistory.CanUndo;

                    Say($"已写入 {Path.GetFileName(currentFile)}（{write.Message}；备份：{backup}）");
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
