// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QScope.Host.Models;
using QScope.Host.Services;
namespace QScope.Host;

// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
// MainWindow 的 partial 拆分（OPT-044）：源码回写预览（差异弹窗 / VS Code）与 PyQt 撤销
// 只做剪切-粘贴，不改任何逻辑；所有实例成员与主文件共享同一个 partial 类。
public partial class MainWindow : Window
{
    // ---------------- 源码回写预览 ----------------

    // ---------------- PyQt 模式撤销（Ctrl+Z） ----------------

    /// <summary>
    /// 记一条撤销信息。只认属性改动 `SET:&lt;id&gt;:&lt;prop&gt;:&lt;value&gt;`；
    /// `SETSEG`（富文本片段）、SELECT、PICK、UNSET 自己等都不进栈。
    /// 原值由探针在改动前记下（探针才拿得到控件真实状态），这里只管顺序。
    /// </summary>
    private void RecordPyQtUndo(string cmd)
    {
        if (_mode != "pyqt") return;
        if (!cmd.StartsWith("SET:", StringComparison.Ordinal)) return;
        var parts = cmd.Split(':', 4);   // SET : id : prop : value（value 内可含冒号）
        if (parts.Length < 3) return;
        _pyqtUndo.Add((parts[1], parts[2]));
        if (_pyqtUndo.Count > PyQtUndoCapacity) _pyqtUndo.RemoveAt(0);
    }

    /// <summary>撤销上一条 PyQt 改动：让探针把该属性还原成改动前的值。</summary>
    private void UndoPyQtLastChange()
    {
        if (!_session.IsRunning)
        {
            AppendLog("目标程序未运行，无法撤销");
            return;
        }
        if (_pyqtUndo.Count == 0)
        {
            AppendLog("没有可撤销的改动");
            return;
        }
        var e = _pyqtUndo[^1];
        _pyqtUndo.RemoveAt(_pyqtUndo.Count - 1);
        _session.SendCommand($"UNSET:{e.Id}:{e.Prop}");
        AppendLog($"已撤销：{e.Prop}（剩 {_pyqtUndo.Count} 步）");
    }

    /// <summary>清空 PyQt 撤销栈（换工程 / 源码回写成功后：那些改动已经不是"未保存"了）。</summary>
    private void ClearPyQtUndo()
    {
        if (_pyqtUndo.Count > 0) _pyqtUndo.Clear();
    }

    private void ShowPatchDialog(SourcePatch patch)
    {
        var bg = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        var panel = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2C));
        var border = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F));
        var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x9A));
        var green = new SolidColorBrush(Color.FromRgb(0x6B, 0xE8, 0x9E));
        var yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20));

        var win = new Window
        {
            Title = "源码回写预览",
            Width = 760,
            Height = 520,
            Background = bg,
            Foreground = WhiteBrush,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
        };

        var root = new DockPanel { Margin = new Thickness(12) };

        // 先统计总改动数（PATCH_ALL 走 MultiFiles，单控件走 Edits）
        int totalEditsPre = 0;
        if (patch.MultiFiles is { Count: > 0 })
            foreach (var fp in patch.MultiFiles)
                totalEditsPre += fp.Edits?.Count ?? 0;
        else
            totalEditsPre = patch.Edits?.Count ?? 0;

        // 底部按钮
        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 10),
        };
        var btnApply = new Button
        {
            Content = totalEditsPre > 0 ? $"保存修改（{totalEditsPre} 处）" : "没有可写入的修改",
            Style = (Style)FindResource("AccentBtn"),
            IsEnabled = totalEditsPre > 0,
        };
        var btnCancel = new Button { Content = "取消", Style = (Style)FindResource("Btn"), Margin = new Thickness(6, 0, 0, 0) };
        btnBar.Children.Add(btnApply);
        btnBar.Children.Add(btnCancel);
        DockPanel.SetDock(btnBar, Dock.Bottom);
        root.Children.Add(btnBar);

        // 内容
        var body = new StackPanel();

        void RenderEdits(List<PatchEdit> edits, string filePath)
        {
            body.Children.Add(new TextBlock
            {
                Text = filePath,
                Foreground = DimBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
            });
            foreach (var e in edits)
            {
                body.Children.Add(new TextBlock
                {
                    Text = $"第 {e.Line} 行 · {e.Note}",
                    Foreground = AccentLightBrush(),
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 6, 0, 2),
                });
                body.Children.Add(new TextBlock
                {
                    Text = "- " + e.Old,
                    Foreground = red,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                });
                body.Children.Add(new TextBlock
                {
                    Text = "+ " + e.New,
                    Foreground = green,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 4),
                });
            }
        }

        int totalEdits = 0;
        if (patch.MultiFiles is { Count: > 0 })
        {
            foreach (var fp in patch.MultiFiles)
            {
                if (fp.Edits is { Count: > 0 })
                {
                    RenderEdits(fp.Edits, fp.File);
                    totalEdits += fp.Edits.Count;
                }
            }
        }
        else if (patch.Edits is { Count: > 0 })
        {
            RenderEdits(patch.Edits, patch.File);
            totalEdits = patch.Edits.Count;
        }

        if (totalEdits == 0)
        {
            body.Children.Add(new TextBlock { Text = "没有可自动回写的改动。", Foreground = YellowBrushRef() });
        }
        else
        {
            body.Children.Add(new TextBlock
            {
                Text = $"共 {totalEdits} 处改动",
                Foreground = OkBrush,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 0),
            });
        }

        if (patch.Skipped is { Count: > 0 })
        {
            body.Children.Add(new TextBlock
            {
                Text = "以下属性无法自动回写：",
                Foreground = YellowBrushRef(),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 2),
            });
            foreach (var s in patch.Skipped!)
                body.Children.Add(new TextBlock { Text = "· " + s, Foreground = YellowBrushRef(), TextWrapping = TextWrapping.Wrap });
        }

        // 改过 objectName：把「工程里还有谁引用了旧名字」列出来。
        // 回写只改 setObjectName 那一处，引用一律不碰——跨文件改不干净就是静默失效
        // （控件还在、QSS 的 #id 失效），比直接报错难查得多。点一行可用 VSCode 打开定位。
        if (patch.RenameRefs is { Count: > 0 })
        {
            var firstRef = patch.RenameRefs[0];
            body.Children.Add(new TextBlock
            {
                Text = $"⚠ 已改名 {firstRef.Old} → {firstRef.New}：下面 {patch.RenameRefs.Count} 处仍引用旧名字（不会自动修改）",
                Foreground = YellowBrushRef(),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 2),
            });
            foreach (var r in patch.RenameRefs)
            {
                string shown = r.File;
                var projRoot = _current?.Path;
                if (!string.IsNullOrEmpty(projRoot)
                    && shown.StartsWith(projRoot, StringComparison.OrdinalIgnoreCase))
                    shown = shown[projRoot.Length..].TrimStart('\\', '/');
                string target = $"{r.File}:{r.Line}";
                var line = new TextBlock
                {
                    Text = $"{shown}:{r.Line}   {r.Text}",
                    Foreground = DimBrush,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 2),
                    ToolTip = target,
                    Cursor = Cursors.Hand,
                };
                line.MouseLeftButtonUp += (_, _) => OpenInVsCode(target);
                body.Children.Add(line);
            }
        }

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        root.Children.Add(scroll);
        win.Content = root;

        btnApply.Click += async (_, _) =>
        {
            btnApply.IsEnabled = false;
            btnApply.Content = "正在保存…";
            AppendLog("正在保存预览中的修改…");
            // 先注册等待器，再发命令，避免快速返回的 APPLY_OK 在等待器建立前丢失。
            var resultTask = _session.WaitForLogAsync("APPLY_", 5000);
            _session.SendCommand("APPLY");
            AppendLog("已请求写入源码，等待结果…");
            var result = await resultTask;
            if (result == null)
            {
                AppendLog("APPLY 超时未收到结果，请查看日志确认");
                btnApply.Content = "保存（超时）";
                btnApply.IsEnabled = true;
                SetBusy(false);
            }
            else if (result.Contains("APPLY_OK"))
            {
                AppendLog("源码写入成功：" + result);
                btnApply.Content = "保存成功 ✓";
                // 已写进源码：控件当前状态就是新基线，再撤销会与源码不一致
                ClearPyQtUndo();
                SetBusy(false);
                // 写入后立即重抓，右侧属性和控件树显示源码中的最新状态。
                _session.SendCommand("TREE");

                // git 自动提交（默认关闭，工具菜单里开）：只提交**本次回写的文件**。
                // 早先的实现在 git 侧用 add -u 整仓暂存，会把用户正在写的业务代码
                // 一起塞进这个 commit；现在把 patch 里真实的文件清单传下去，
                // commit 带 pathspec，暂存区里的其它内容不会被带走。
                var mcpRoot = _current?.Path;
                if (!string.IsNullOrWhiteSpace(mcpRoot) && Services.AppSettings.Load().GitAutoCommit)
                {
                    var ver = VersionTextSafe();
                    var changedFiles = patch.MultiFiles is { Count: > 0 }
                        ? patch.MultiFiles.Select(f => f.File)
                            .Where(f => !string.IsNullOrWhiteSpace(f)).ToList()
                        : (string.IsNullOrWhiteSpace(patch.File)
                            ? new List<string>()
                            : new List<string> { patch.File });
                    _ = Task.Run(() =>
                    {
                        var (ok, detail) = Services.GitIntegration.CommitChangedFiles(mcpRoot, ver, changedFiles);
                        Dispatcher.Invoke(() => AppendLog("[git] " + detail));
                    });
                }
            }
            else
            {
                AppendLog("源码写入失败：" + result);
                btnApply.Content = "保存失败 ✗";
                SetBusy(false);
                btnApply.IsEnabled = true; // 允许重试
                return;
            }
            win.Close();
        };
        btnCancel.Click += (_, _) => win.Close();
        win.Closed += (_, _) =>
        {
            // 取消、关闭或“没有可写入修改”都必须结束忙碌状态，否则下一次保存
            // 会看起来像按钮失效。真正写入成功/失败时这里同样是幂等的。
            BtnSaveAll.IsEnabled = true;
            SetBusy(false);
        };
        win.ShowDialog();
    }

    private Brush AccentLightBrush() => (Brush)Application.Current.FindResource("AccentLightBrush");
    private Brush YellowBrushRef() => (Brush)Application.Current.FindResource("WarnBrush");

    /// <summary>定位 VSCode：PATH 中的 code 命令优先，其次常见安装目录的 Code.exe。</summary>
    private static string? ResolveVsCode()
    {
        var onPath = WhereExecutable("code.cmd") ?? WhereExecutable("code.exe");
        if (onPath != null) return onPath;

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string?[] candidates =
        {
            Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(programFiles, "Microsoft VS Code", "Code.exe"),
            Path.Combine(programFilesX86, "Microsoft VS Code", "Code.exe"),
        };
        return candidates.FirstOrDefault(c => c != null && File.Exists(c));
    }

    private static void OpenInVsCode(string srcPath)
    {
        int colon = srcPath.LastIndexOf(':');
        string file = colon > 2 ? srcPath[..colon] : srcPath;
        string line = colon > 2 ? srcPath[(colon + 1)..] : "1";

        var code = ResolveVsCode();
        if (code != null)
        {
            try
            {
                // Code.exe / code.cmd 均支持 -g file:line
                Process.Start(new ProcessStartInfo
                {
                    FileName = code,
                    Arguments = $"-g \"{file}:{line}\"",
                    UseShellExecute = true,
                });
                return;
            }
            catch { /* 启动失败则落到剪贴板兜底 */ }
        }

        Views.ThemedDialog.Info(null, "QScope", "未找到 VSCode（code 命令不可用），路径已复制到剪贴板");
        try { Clipboard.SetText(srcPath); } catch { /* ignore */ }
    }
}
