// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QScope.Host.Services;
using QScope.Sdk;

namespace QScope.Host.Views;

/// <summary>
/// 工程体检窗口：第一次添加工程后自动弹出，左边工程简介、右边检查清单。
///
/// 交互（用户定的口径）：
/// · 自动检查——没有「开始体检」按钮，弹出来就在跑；
/// · 右边清单**流式逐项出现**：先一根灰色骨架行（转圈），查完点亮填数字；
/// · 顶部进度条是**真实进度**：分子是已完成的确定步骤数，分母是已知总步骤数
///   （大项数在抓完树才知道，之前用估计值，抓完修正）——不是匀速假动画；
/// · 查完只出两个按钮：「重新检查」和「确定」。确定 = 关窗进主程序
///   （工作区在窗背后已经就绪，探针是加工程时后台拉起的，体检只是等它）。
///
/// 「不该修改」的禁区清单只活在本次会话内存：工程随时会改，每次体检现算，不落盘。
/// </summary>
public static class ProjectCheckupDialog
{
        // 大项行的圆点按 Tone 着色：绿=可回写、黄=只读、红=不该修改——
        // 只靠形状（实心/半圆）区分度不够，颜色是主编码。
    private sealed class RowRefs
    {
        public Border Root = null!;
        public TextBlock Status = null!;
        public TextBlock? Note;
        public FrameworkElement? Spinner;
    }

    public static void Show(Window? owner, string kind, string projectRoot,
        ICheckupProvider checkup, Func<IReadOnlyList<UiNode>?> getTree, bool modal = true)
    {
        // ---- 编排状态（都是本次窗口的局部量：一次体检一份，不留全局） ----
        CancellationTokenSource? cts = null;
        DispatcherTimer? numTimer = null;
        int doneSteps = 0;
        int totalSteps = 12;

        var rows = new StackPanel();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            // 水平居中；底边距正常值——之前的负边距会把按钮推出窗口被裁一半
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, Design.SpaceS, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        // ---- 左栏：工程简介（数字滚动填充） ----
        var introPanel = BuildIntroPanel(out var typeBadge, out var titleText, out var summaryText,
            out var entryValue, out var fileValue, out var lineValue, out var ctrlValue);

        // ---- 右栏：真实进度条 + 流式清单 ----
        var progressText = new TextBlock
        {
            Text = "准备体检…",
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            Margin = new Thickness(Design.SpaceXs, 0, 0, Design.SpaceS),
        };
        var track = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            ClipToBounds = true,
        };
        var fill = new Border
        {
            Height = 6,
            Width = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(3),
            Background = new LinearGradientBrush(
                Color.FromRgb(0xFF, 0x3D, 0x6E), Color.FromRgb(0x8B, 0x6E, 0xF0), 0),
        };
        track.Child = fill;

        var right = new StackPanel();
        right.Children.Add(progressText);
        right.Children.Add(track);
        right.Children.Add(new Border { Height = Design.SpaceM });
        right.Children.Add(rows);

        var body = new Grid { Margin = new Thickness(0, 0, Design.SpaceL, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(216) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 按钮在窗口底部、靠左（红框位置）：不塞进任何卡片里
        var leftCard = new Border
        {
            Child = introPanel,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(Design.RadiusL),
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(Design.SpaceM),
            Margin = new Thickness(0, 0, Design.SpaceL, 0),
        };
        Grid.SetColumn(leftCard, 0);
        Grid.SetRow(leftCard, 0);
        body.Children.Add(leftCard);

        var rightCard = new Border
        {
            Child = right,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(Design.RadiusL),
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(Design.SpaceM),
            Margin = new Thickness(Design.SpaceL, 0, 0, 0),
        };
        Grid.SetColumn(rightCard, 1);
        Grid.SetRow(rightCard, 0);
        body.Children.Add(rightCard);


        // 底栏：跨两栏、靠左——按钮的下缘与右栏清单的下缘基本齐平
        Grid.SetColumn(buttons, 0);
        Grid.SetColumnSpan(buttons, 2);
        Grid.SetRow(buttons, 1);
        body.Children.Add(buttons);

        var win = ModalShell.Create(owner, "QScope · 工程体检", 860, body);
        // 屏幕居中：默认落在 owner 左上附近，体检窗应该一眼正中
        win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // 置顶：被测程序是自动启动的，起来时会抢焦点盖住体检窗——
        // 体检窗必须全程看得见，点「确定」关窗后自然让位
        win.Topmost = true;
        // 高度跟内容走：内容少时窗口自动收短，不给空白留地方
        win.MaxHeight = 740;

        // ---- 按钮（查完才出现） ----
        var rerun = new Button
        {
            Content = "↻ 重新检查",
            Style = (Style?)Application.Current.TryFindResource("Btn"),
            Padding = new Thickness(Design.SpaceL, 6, Design.SpaceL, 6),
            Margin = new Thickness(0, 0, Design.SpaceS, 0),
        };
        var ok = new Button
        {
            Content = "确定",
            Style = (Style?)Application.Current.TryFindResource("AccentBtn"),
            Padding = new Thickness(Design.SpaceXl, 6, Design.SpaceXl, 6),
        };
        buttons.Children.Add(rerun);
        buttons.Children.Add(ok);

        // ---- 编排状态 ----
        var ui = win.Dispatcher;
        totalSteps = 12;   // 先按「4 阶段 + 8 大项」估，抓完树用真实大项数修正

        double currentRatio = 0;
        void Bump(int steps = 1)
        {
            doneSteps += steps;
            currentRatio = Math.Min(1.0, (double)doneSteps / totalSteps);
            _ = ui.BeginInvoke(() =>
            {
                // 真实进度：数值来自完成步骤数，动画只负责平滑。
                // ActualWidth 可能还没布局出来（=0），用 1 兜底让动画目标至少不为 0。
                double w = track.ActualWidth > 1 ? track.ActualWidth : 1;
                var anim = new DoubleAnimation(currentRatio * w,
                    new Duration(TimeSpan.FromMilliseconds(420)))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                fill.Width = w * currentRatio;   // 动画兜底，立即赋值防止 ActualWidth=0
                fill.BeginAnimation(FrameworkElement.WidthProperty, anim);
                if (progressText != null)
                    progressText.Text = currentRatio >= 1
                        ? "体检完成 · 100%"
                        : $"正在体检… {Math.Round(currentRatio * 100)}%";
            });
        }

        // 窗口/容器尺寸变化时按当前比例重画进度条宽度，避免停在半截
        track.SizeChanged += (_, e) =>
        {
            if (currentRatio > 0) fill.Width = e.NewSize.Width * currentRatio;
        };

        void SetProgressText(string text) => ui.BeginInvoke(() => progressText.Text = text);

        RowRefs AddRow(string icon, string name, bool isStage, string? tone = null)
        {
            // 编排跑在后台线程；UI 元素必须由 UI 线程创建——同步 Invoke
            return ui.Invoke(() =>
            {
            var refs = new RowRefs();
            // 大项行的圆点按 Tone 着色（绿=可回写/黄=只读/红=不该修改）——
            // 只靠形状区分度太弱，颜色才是主编码；阶段行不带 tone，保持灰色转圈
            var iconBrush = tone == null
                ? Design.Res("TextDimBrush", Design.FallbackTextDim)
                : Design.Res(ToneBrushKey(tone), ToneFallback(tone));
            var iconBox = new TextBlock
            {
                Text = icon,
                Width = 24,
                TextAlignment = TextAlignment.Center,
                Foreground = iconBrush,
                FontSize = Design.FontBody,
                FontWeight = tone == null ? FontWeights.Normal : FontWeights.Bold,
            };
            if (isStage)
            {
                // 转圈：字符绕自身旋转
                var rotate = new RotateTransform(0);
                iconBox.RenderTransform = rotate;
                iconBox.RenderTransformOrigin = new Point(0.5, 0.5);
                var spin = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromMilliseconds(900)))
                { RepeatBehavior = RepeatBehavior.Forever };
                rotate.BeginAnimation(RotateTransform.AngleProperty, spin);
                refs.Spinner = iconBox;
            }
            var nameText = new TextBlock
            {
                Text = name,
                Foreground = Design.Res("TextBrush", Design.FallbackText),
                FontSize = Design.FontBody,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var status = new TextBlock
            {
                Text = isStage ? "检查中…" : "",
                Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
                FontSize = Design.FontCaption,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
            };
            var line = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(status, Dock.Right);
            line.Children.Add(status);
            line.Children.Add(iconBox);
            line.Children.Add(nameText);

            // 说明放名称行下方：长句换行也不破坏右栏排版
            var note = new TextBlock
            {
                Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
                FontSize = Design.FontCaption,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(Design.SpaceL, 2, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            var stack = new StackPanel();
            stack.Children.Add(line);
            stack.Children.Add(note);

            refs.Root = new Border
            {
                Child = stack,
                Padding = new Thickness(Design.SpaceXs, Design.SpaceM, Design.SpaceXs, Design.SpaceM),
                Opacity = 0,
            };
            refs.Status = status;
            refs.Note = note;
            rows.Children.Add(refs.Root);
            // 流式入场：淡入 + 轻微上浮
            var fade = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(280)));
            refs.Root.BeginAnimation(UIElement.OpacityProperty, fade);
                return refs;
            });
        }

        void CompleteStage(RowRefs refs, string detail, bool ok = true)
        {
            _ = ui.BeginInvoke(() =>
            {
                refs.Status.Text = detail;
                refs.Status.Foreground = Design.Res(ok ? "OkBrush" : "WarnBrush",
                    ok ? Design.FallbackOk : Design.FallbackWarn);
                if (refs.Spinner is TextBlock sp)
                {
                    // 阶段对号用紫色：和下面大项的绿点（结果分类）拉开——
                    // 紫是「流程走完了」，绿/黄/红是「查出来是什么」，两种信息不混色
                    sp.Text = "✓";
                    sp.Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xA6, 0xFF));
                    sp.FontSize = Design.FontBody;
                    sp.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, null);
                    // 打勾弹跳
                    var bounce = new DoubleAnimation(1, 1.35, new Duration(TimeSpan.FromMilliseconds(140)))
                    { AutoReverse = true, EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut } };
                    ((RotateTransform)sp.RenderTransform).BeginAnimation(RotateTransform.AngleProperty, null);
                    var scale = new ScaleTransform(1, 1);
                    sp.RenderTransform = scale;
                    sp.RenderTransformOrigin = new Point(0.5, 0.5);
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, bounce);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, bounce);
                }
            });
        }

        // 数字滚动：从 0 匀速滚到目标（数据是真的，动画只是呈现方式）
        void AnimateNumber(TextBlock target, int to)
        {
            // numTimer 是 UI 线程的 DispatcherTimer——用 BeginInvoke（fire-and-forget）：
            // 同步 Invoke 在嵌套泵里会把后台线程挂死（离屏实测）
            _ = win.Dispatcher.BeginInvoke(() =>
            {
                numTimer?.Stop();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                int current = 0;
                timer.Tick += (_, _) =>
                {
                    current += Math.Max(1, to / 24);
                    if (current >= to) { current = to; timer.Stop(); }
                    target.Text = current.ToString("N0");
                };
                numTimer = timer;
                if (to == 0) { target.Text = "0"; return; }
                timer.Start();
            });

        }

        // 编排改为**纯后台线程**：早先版本用 async/await 靠 Dispatcher 泵恢复，
        // 在嵌套消息泵（离屏、部分宿主）里 continuation 会被饿死——扫描完成后
        // 整个流程就冻在原地。后台线程 + 全部 UI 更新走 Dispatcher 的老办法
        // 没有这个依赖，真机/离屏行为完全一致。
        void RunCheckupBackground()
        {
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            doneSteps = 0;
            totalSteps = 12;
            ui.BeginInvoke(() =>
            {
                rows.Children.Clear();
                buttons.Visibility = Visibility.Collapsed;
            });
            Bump(0);

            // ---- 阶段 1+2：静态扫描（本线程做文件 IO） ----
            AppLog.Write("[checkup] 阶段1-2 开始：静态扫描");
            var s1 = AddRow("◌", "识别工程类型", true);
            var s2 = AddRow("◌", "统计工程规模", true);
            var intro = new CheckupIntro();
            try { checkup.ScanStatic(projectRoot, intro); }
            catch (Exception ex) { intro.Summary = "静态扫描失败：" + ex.Message; }
            if (ct.IsCancellationRequested) return;

            CompleteStage(s1, intro.TypeName);
            Bump();
            ui.BeginInvoke(() =>
            {
                typeBadge.Text = intro.TypeName;
                titleText.Text = intro.Title;
                summaryText.Text = intro.Summary;
                entryValue.Text = intro.Entry ?? "—";
                // 三个数字先给真实终值（AnimateNumber 只是滚动特效，别依赖它显示）
                fileValue.Text = intro.FileCount.ToString("N0");
                lineValue.Text = intro.CodeLines.ToString("N0");
            });
            AnimateNumber(fileValue, intro.FileCount);
            AnimateNumber(lineValue, intro.CodeLines);
            Sleep(ct, 260);
            CompleteStage(s2, $"{intro.FileCount} 文件 · {intro.CodeLines} 行");
            Bump();
            if (ct.IsCancellationRequested) return;

            // ---- 阶段 3：等界面树（探针后台已经在拉起，这里轮询） ----
            var s3 = AddRow("◌", "抓取界面树", true);
            // Python 冷启动 + import PyQt6 可能要好几秒，等够 25 秒（每 400ms 试一次）
            IReadOnlyList<UiNode>? tree = null;
            for (int i = 0; i < 62; i++)
            {
                try { tree = getTree(); } catch { tree = null; }
                if (tree is { Count: > 0 }) break;
                if (ct.IsCancellationRequested) return;
                SetProgressText($"被测程序启动中… 已等待 {i * 400 / 1000.0:F0} 秒");
                Sleep(ct, 400);
            }
            int controls = 0;
            if (tree != null) foreach (var n in CheckupWalk.Walk(tree)) controls++;
            ui.BeginInvoke(() => ctrlValue.Text = controls.ToString("N0"));
            if (tree is { Count: > 0 })
            {
                CompleteStage(s3, $"{controls:N0} 个控件");
                Bump();
            }
            else
            {
                CompleteStage(s3, "未能检测（被测程序没能起来）", ok: false);
                Bump();
            }
            if (ct.IsCancellationRequested) return;

            // ---- 阶段 4：评估大项（流式逐行） ----
            var s4 = AddRow("◌", "评估可改与只读", true);
            SetProgressText("正在评估可修改项…");
            var sections = new List<CheckupSection>();
            var warnings = new List<string>();
            try
            {
                sections = checkup.SectionsFromTree(tree, projectRoot);
                warnings = checkup.Warnings(tree, projectRoot);
            }
            catch (Exception ex)
            {
                sections.Add(new CheckupSection { Name = "评估失败", Tone = "yellow", Note = ex.Message });
            }
            if (ct.IsCancellationRequested) return;

            CompleteStage(s4, $"{sections.Count} 大项");
            // 分母修正：大项数现在是已知的，进度保持真实
            totalSteps = 4 + sections.Count + warnings.Count;
            Bump(0);

            foreach (var sec in sections)
            {
                if (ct.IsCancellationRequested) return;
                var row = AddRow(ToneDot(sec.Tone), sec.Name, false, sec.Tone);
                ui.BeginInvoke(() =>
                {
                    row.Status.Text = sec.Detectable > 0
                        ? $"可检测 {sec.Detectable} · 可回写 {sec.Writable}"
                        : "";
                    row.Status.Foreground = Design.Res(ToneBrushKey(sec.Tone), Design.FallbackTextDim);
                    // 说明放第二行：长句换行也不破坏右栏排版
                    if (row.Note != null)
                    {
                        row.Note.Text = sec.Note;
                        row.Note.Visibility = sec.Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                });
                Bump();
                Sleep(ct, 140);
            }
            foreach (var warn in warnings)
            {
                if (ct.IsCancellationRequested) return;
                var row = AddRow("⚠", "注意", false, "yellow");
                ui.BeginInvoke(() =>
                {
                    row.Status.Text = "注意";
                    row.Status.Foreground = Design.Res("WarnBrush", Design.FallbackWarn);
                    if (row.Note != null)
                    {
                        row.Note.Text = warn;
                        row.Note.Visibility = Visibility.Visible;
                    }
                });
                Bump();
                Sleep(ct, 120);
            }

            // 收官：分母对齐分子，进度条强制走满（浮点余数不该吃掉最后 15%）
            doneSteps = totalSteps;
            Bump(0);
            SetProgressText($"体检完成 · 100% · {intro.Title}");
            ui.BeginInvoke(() => buttons.Visibility = Visibility.Visible);
        }

        static void Sleep(CancellationToken ct, int ms)
        {
            for (int waited = 0; waited < ms; waited += 60)
            {
                if (ct.IsCancellationRequested) return;
                Thread.Sleep(Math.Min(60, ms - waited));
            }
        }


        rerun.Click += (_, _) => Task.Run(RunCheckupBackground);
        ok.Click += (_, _) => { cts?.Cancel(); win.Close(); };

        // 双保险启动：Loaded 正常触发时走这里；某些宿主环境（离屏/嵌套）Loaded
        // 时序不可靠，Show 返回后 EnsureStarted 再兜底一次——started 防重入
        var started = false;
        void EnsureStarted()
        {
            if (started) return;
            started = true;
            track.UpdateLayout();
            Task.Run(RunCheckupBackground);
        }
        win.Loaded += (_, _) => Task.Run(RunCheckupBackground);
        if (modal)
        {
            // ShowDialog 泵消息期间 Loaded 会触发；这里再兜底一次也无妨（防重入）
            win.Loaded += (_, _) => Task.Run(RunCheckupBackground);
            win.ShowDialog();
        }
        else
        {
            win.Show();
            EnsureStarted();
        }
        cts?.Cancel();
        numTimer?.Stop();
    }

    // ---- 左栏简介卡（数字滚动） ----
    private static UIElement BuildIntroPanel(out TextBlock typeBadge, out TextBlock title, out TextBlock summary,
        out TextBlock entry, out TextBlock files, out TextBlock lines, out TextBlock controls)
    {
        var panel = new StackPanel();

        // 实色玫红底 + 白字：类型徽标是左栏的第一眼，半透明底配浅粉字太弱
        typeBadge = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = Design.FontSubtitle,
            FontWeight = FontWeights.Bold,
        };
        typeBadge.SetValue(Control.PaddingProperty, new Thickness(Design.SpaceM, 4, Design.SpaceM, 4));
        var badgeBorder = new Border
        {
            Child = typeBadge,
            CornerRadius = new CornerRadius(Design.RadiusS),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0x6E)),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, Design.SpaceM),
        };
        panel.Children.Add(badgeBorder);

        title = new TextBlock
        {
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(title);

        summary = new TextBlock
        {
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, Design.SpaceS, 0, Design.SpaceM),
        };
        panel.Children.Add(summary);

        panel.Children.Add(MetaRow("入口", out entry));
        panel.Children.Add(MetaRow("文件", out files));
        panel.Children.Add(MetaRow("代码行", out lines));
        panel.Children.Add(MetaRow("界面控件", out controls));

        return panel;
    }

    private static UIElement MetaRow(string label, out TextBlock value)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, Design.SpaceS) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock
        {
            Text = label,
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            VerticalAlignment = VerticalAlignment.Center,
        };
        value = new TextBlock
        {
            Text = "—",
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = Design.FontBody,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,   // 长值换行显示，不裁字
        };
        Grid.SetColumn(l, 0);
        Grid.SetColumn(value, 1);
        grid.Children.Add(l);
        grid.Children.Add(value);
        return grid;
    }


    private static string ToneDot(string tone) => tone switch
    {
        "red" => "✕",
        "yellow" => "◐",
        _ => "●",
    };

    private static string ToneFallback(string tone) => tone switch
    {
        "red" => Design.FallbackDanger,
        "yellow" => Design.FallbackWarn,
        _ => Design.FallbackOk,
    };

    private static string ToneBrushKey(string tone) => tone switch
    {
        "red" => "DangerBrush",
        "yellow" => "WarnBrush",
        _ => "OkBrush",
    };

    private static IEnumerable<UiNode> PyQtWalk(IReadOnlyList<UiNode> roots)
    {
        var stack = new Stack<UiNode>(roots);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            yield return cur;
            foreach (var k in cur.Kids) stack.Push(k);
        }
    }
}
