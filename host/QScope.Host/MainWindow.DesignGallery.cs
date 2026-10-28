// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QScope.Host.Models;

namespace QScope.Host;

/// <summary>
/// 设计参考：随包的 83 个产品设计系统（DESIGN.md），供"把界面改成某种风格"时挑风格 + 拿规则。
///
/// 为什么放在首页而不是工程内：
/// - 看风格是"开工前的准备"（挑好风格再决定改哪个界面），和工程库同级；
/// - 工程内的注意力应该全给树/属性/预览，不该塞一个素材库。
///
/// 设计分寸：
/// - 分组用上游 README 的 10 个分类；筛选只做"分类 chip + 搜索"两个维度——
///   不做风格标签（要从文档语义猜"暖色/极简"，启发式必不准，伪功能）；
/// - 卡片不截图，用 DESIGN.md 提取的主色做三条色带（零图片成本、永远清晰）；
/// - 点卡片 → 详情浮层，两个复制按钮：带 MCP 的提示词 / 不带 MCP 的内联 tokens。
///   后者才是真正的开箱可用——AI 没接 MCP 也能照着改。
/// </summary>
public partial class MainWindow
{
    private DesignIndex? _designIndex;
    private Grid? _galleryPanel;
    private StackPanel? _galleryCards;
    private TextBlock? _galleryCount;
    private string _galleryCategory = "";      // "" = 全部
    private string _gallerySearch = "";

    // ---------------- 数据 ----------------

    /// <summary>
    /// 读随包索引。agentDir 取自启动时的探针目录定位（exe 旁 agent\）。
    /// 读不到就明确说"库缺失"，不显示一个空面板让人以为没数据。
    /// </summary>
    private DesignIndex? LoadDesignIndex()
    {
        if (_designIndex != null) return _designIndex;
        try
        {
            var path = Path.Combine(_agentDir ?? "", "design-md", "index.json");
            if (!File.Exists(path))
            {
                AppendLog("设计参考不可用：随包索引缺失（" + path + "）");
                return null;
            }
            _designIndex = JsonSerializer.Deserialize<DesignIndex>(File.ReadAllText(path));
            if (_designIndex == null || _designIndex.Items.Count == 0)
            {
                AppendLog("设计参考不可用：索引为空");
                _designIndex = null;
            }
        }
        catch (Exception ex)
        {
            AppendLog("设计参考加载失败：" + ex.Message);
            _designIndex = null;
        }
        return _designIndex;
    }

    // ---------------- 入口 ----------------

    /// <summary>首页/菜单的「设计参考」入口：构建（首次）并显示面板。</summary>
    private void ShowDesignGallery()
    {
        var index = LoadDesignIndex();
        if (index == null)
        {
            Views.ThemedDialog.Warn(this, "设计参考",
                "随包设计库缺失或损坏。\n\n"
                + "请确认 QScope 安装目录下有 agent\\design-md\\index.json——"
                + "如果是自己拷贝出来的版本，这部分文件可能没带上，重装一次即可。");
            return;
        }
        if (_galleryPanel == null)
        {
            BuildGalleryPanel(index);
        }
        // 面板与工程库同层叠放（工程库 LibraryRoot 也是整屏覆盖）
        _galleryPanel!.Visibility = Visibility.Visible;
        RefreshGallery();
    }

    private void HideDesignGallery()
    {
        if (_galleryPanel != null) _galleryPanel.Visibility = Visibility.Collapsed;
    }

    // ---------------- 面板构建 ----------------

    private void BuildGalleryPanel(DesignIndex index)
    {
        var root = new Grid { Background = (Brush)FindResource("BgBrush"), Visibility = Visibility.Collapsed };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- 头部：返回 + 标题 + 搜索 ----
        var head = new Grid { Margin = new Thickness(20, 14, 20, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var back = new Button
        {
            Content = "← 返回",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 14, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Style = TryFindResource("Btn") as Style,
        };
        back.Click += (_, _) => HideDesignGallery();
        Grid.SetColumn(back, 0);
        head.Children.Add(back);

        var titlePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titlePanel.Children.Add(new TextBlock
        {
            Text = "设计参考",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
        });
        titlePanel.Children.Add(new TextBlock
        {
            Text = $"{index.Items.Count} 个产品的设计系统 · 来源 {index.Source.Repo} @ "
                   + $"{index.Source.Commit[..7]}（{index.Source.License}）· 点卡片取规则或复制提示词",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextDimBrush"),
            Margin = new Thickness(0, 2, 0, 0),
        });
        Grid.SetColumn(titlePanel, 1);
        head.Children.Add(titlePanel);

        var search = new TextBox
        {
            Width = 220,
            Padding = new Thickness(7, 4, 7, 4),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Foreground = (Brush)FindResource("TextBrush"),
            ToolTip = "按品牌名或风格词过滤",
        };
        search.TextChanged += (_, _) =>
        {
            _gallerySearch = search.Text.Trim();
            RefreshGallery();
        };
        Grid.SetColumn(search, 2);
        head.Children.Add(search);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        // ---- 分类 chip 行 ----
        var chips = new WrapPanel { Margin = new Thickness(20, 2, 20, 6) };
        void AddChip(string label, string value)
        {
            var chip = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = label,
                FontSize = 11,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = value,
            };
            if (TryFindResource("TogglePick") is Style st) chip.Style = st;
            chip.Click += (_, _) =>
            {
                _galleryCategory = value;
                foreach (var c in chips.Children)
                    if (c is System.Windows.Controls.Primitives.ToggleButton tb)
                        tb.IsChecked = (string)tb.Tag == value;
                RefreshGallery();
            };
            chips.Children.Add(chip);
        }
        AddChip("全部", "");
        foreach (var cat in index.Categories) AddChip(cat, cat);
        Grid.SetRow(chips, 1);
        root.Children.Add(chips);

        // ---- 卡片区 ----
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(20, 0, 20, 16),
        };
        var stack = new StackPanel();
        _galleryCount = new TextBlock
        {
            FontSize = 11,
            Foreground = (Brush)FindResource("TextDimBrush"),
            Margin = new Thickness(2, 0, 0, 8),
        };
        stack.Children.Add(_galleryCount);
        _galleryCards = new StackPanel();
        stack.Children.Add(_galleryCards);
        scroll.Content = stack;
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        // 与工程库同层（LibraryRoot 的父容器），覆盖整个内容区
        if (LibraryRoot.Parent is Panel parentPanel)
        {
            Grid.SetRow(root, Grid.GetRow(LibraryRoot));
            Grid.SetRowSpan(root, Grid.GetRowSpan(LibraryRoot));
            parentPanel.Children.Add(root);
        }
        _galleryPanel = root;

        // 初始选中「全部」
        if (chips.Children.Count > 0 &&
            chips.Children[0] is System.Windows.Controls.Primitives.ToggleButton first)
            first.IsChecked = true;
    }

    // ---------------- 筛选与渲染 ----------------

    private void RefreshGallery()
    {
        var index = _designIndex;
        if (index == null || _galleryCards == null || _galleryCount == null) return;

        var filtered = index.Items.Where(i =>
                (_galleryCategory.Length == 0 || i.Category == _galleryCategory)
                && (_gallerySearch.Length == 0
                    || i.Name.Contains(_gallerySearch, StringComparison.OrdinalIgnoreCase)
                    || i.Tagline.Contains(_gallerySearch, StringComparison.OrdinalIgnoreCase)
                    || i.Slug.Contains(_gallerySearch, StringComparison.OrdinalIgnoreCase)
                    || i.Category.Contains(_gallerySearch, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        _galleryCount.Text = filtered.Count == 0
            ? "没有匹配的设计系统"
            : $"{filtered.Count} 个设计系统"
              + (_galleryCategory.Length > 0 ? $"，分类「{_galleryCategory}」" : "");

        _galleryCards.Children.Clear();
        string? lastCategory = null;
        WrapPanel? grid = null;
        foreach (var item in filtered)
        {
            if (item.Category != lastCategory)
            {
                lastCategory = item.Category;
                // 只在「全部」视图下显示分组标题；选了分类就不重复标题
                if (_galleryCategory.Length == 0)
                {
                    _galleryCards.Children.Add(new TextBlock
                    {
                        Text = item.Category,
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)FindResource("TextDimBrush"),
                        Margin = new Thickness(2, 12, 0, 6),
                    });
                }
                grid = new WrapPanel();
                _galleryCards.Children.Add(grid);
            }
            grid!.Children.Add(BuildDesignCard(item));
        }
    }

    /// <summary>卡片：三条色带 + 名称 + 一句话风格 + 分类。整卡可点（不截缩略图）。</summary>
    private Border BuildDesignCard(DesignSystemItem item)
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var colors = item.Colors.Count > 0 ? item.Colors : new List<string> { "#333333", "#555555", "#777777" };
        foreach (var hex in colors.Take(3))
        {
            Border swatch = new()
            {
                Height = 26,
                Width = 52,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, 6, 0),
            };
            try { swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { swatch.Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)); }
            swatches.Children.Add(swatch);
        }

        var panel = new StackPanel();
        panel.Children.Add(swatches);
        panel.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(new TextBlock
        {
            Text = item.Tagline,
            FontSize = 10.5,
            Foreground = (Brush)FindResource("TextDimBrush"),
            TextWrapping = TextWrapping.Wrap,
            Height = 30,
            Margin = new Thickness(0, 3, 0, 0),
        });
        panel.Children.Add(new TextBlock
        {
            Text = item.CategoryShort + (item.Font.Length > 0 ? "　·　" + item.Font : ""),
            FontSize = 10,
            Foreground = (Brush)FindResource("TextDimBrush"),
            Opacity = 0.75,
            Margin = new Thickness(0, 5, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var card = new Border
        {
            Width = 196,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(10, 10, 10, 10),
            CornerRadius = new CornerRadius(7),
            Background = (Brush)FindResource("Panel2Brush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = panel,
            ToolTip = "点击查看设计规则 / 复制提示词",
        };
        card.MouseLeftButtonUp += (_, _) => ShowDesignDetail(item);
        return card;
    }

    // ---------------- 详情浮层 ----------------

    private void ShowDesignDetail(DesignSystemItem item)
    {
        var dim = (Brush)FindResource("TextDimBrush");
        var text = (Brush)FindResource("TextBrush");
        var accent = (Brush)FindResource("AccentLightBrush");

        var body = new StackPanel { Width = 560 };
        body.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
        });
        body.Children.Add(new TextBlock
        {
            Text = $"{item.Category}　·　{item.Tagline}",
            FontSize = 11.5,
            Foreground = dim,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        });

        // 色板
        body.Children.Add(Views.ModalShell.Section("色板"));
        var swatchRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var hex in item.Colors)
        {
            var col = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var box = new Border
            {
                Width = 64,
                Height = 34,
                CornerRadius = new CornerRadius(4),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 3),
            };
            try { box.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { box.Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)); }
            col.Children.Add(box);
            col.Children.Add(new TextBlock { Text = hex, FontSize = 10, Foreground = dim });
            swatchRow.Children.Add(col);
        }
        body.Children.Add(swatchRow);

        if (item.Font.Length > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "字体：" + item.Font,
                FontSize = 12,
                Foreground = text,
                Margin = new Thickness(0, 8, 0, 0),
            });
        }

        if (item.Dos.Count > 0)
        {
            Views.ModalShell.Section("Do's & Don'ts（节选）");
            foreach (var line in item.Dos)
            {
                body.Children.Add(new TextBlock
                {
                    Text = "· " + line,
                    FontSize = 11.5,
                    Foreground = dim,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }
        }

        var panel = new StackPanel();
        panel.Children.Add(body);

        // 两个复制按钮 + 关闭。提示词两段式：带 MCP 让 AI 自己查库；不带 MCP 把关键
        // tokens 内联进提示词——没接 MCP 的 AI 也能照着改，这是"开箱可用"的关键。
        var promptWithMcp =
            $"请用 QScope 的 MCP 工具把界面改成 {item.Name} 的风格：\n"
            + $"1) 调用 get_design_system(name=\"{item.Slug}\") 读取该设计系统的完整规则；\n"
            + "2) 用 get_tree 找到要改的节点；\n"
            + "3) 按文档里的色板 / 字体 / 间距 / 圆角逐项用 set_property 修改；\n"
            + "4) 遵守文档里的 Do's & Don'ts，不要只抄颜色。改完告诉我改了哪些属性。";

        var inlineTokens = new StringBuilder();
        inlineTokens.AppendLine($"请把界面改成 {item.Name} 的风格，参考以下规则：");
        inlineTokens.AppendLine($"- 主色 / 辅色 / 底色：{string.Join(" / ", item.Colors)}");
        if (item.Font.Length > 0) inlineTokens.AppendLine($"- 字体：{item.Font}");
        if (item.Dos.Count > 0)
        {
            inlineTokens.AppendLine("- 关键约束：");
            foreach (var d in item.Dos) inlineTokens.AppendLine("  · " + d);
        }
        inlineTokens.AppendLine("- 不要只改颜色，间距、圆角与层次也要按该风格处理。");
        var promptPlain = inlineTokens.ToString();

        // 关闭按钮的窗口引用晚绑：回调定义在 Create 之前，用局部变量接住
        Window? dlg = null;
        panel.Children.Add(Views.ModalShell.Buttons(
            ("复制提示词（不带 MCP）", false, () => CopyToClipboard(promptPlain, "提示词已复制（可直接粘贴给任意 AI）")),
            ("复制提示词（带 MCP）", false, () => CopyToClipboard(promptWithMcp, "提示词已复制（AI 会自己调 get_design_system 取规则）")),
            ("关闭", true, () => dlg?.Close())));

        dlg = Views.ModalShell.Create(this, "设计参考 · " + item.Name, 620, panel);
        dlg.ShowDialog();
    }

    private void CopyToClipboard(string content, string toast)
    {
        try
        {
            Clipboard.SetText(content);
            AppendLog(toast);
        }
        catch (Exception ex)
        {
            AppendLog("复制失败：" + ex.Message);
        }
    }
}
