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
/// 位置的分寸（用户两次纠正过的结论）：
/// - **嵌在工程库页面的内容区里**（LibraryRoot 的 Row 1），不是盖住整个工作区的新层——
///   后者会盖掉标题和菜单，看着像另一个软件；
/// - 挑风格是"开工前的准备"，和选工程同一屏，但不抢整个窗口。
///
/// 卡片的分寸（用户反馈"看不出这是个啥"）：
/// - 用色板 + 字体**画一个迷你界面**（标题条 / 正文行 / 按钮），让人一眼看出气质；
///   比截图省事（不依赖外部图片）、比英文 tagline 直观；
/// - 底部一排小圆点展示主题色；分类用中文（英文分类名看不懂是用户原话）。
///
/// 布局：WrapPanel 按窗口宽度自动换列，只允许竖向滚动（显式关掉横向滚动条）。
/// </summary>
public partial class MainWindow
{
    private DesignIndex? _designIndex;
    private Grid? _galleryPanel;
    private StackPanel? _galleryCards;
    private TextBlock? _galleryCount;
    private WrapPanel? _galleryChips;
    private ScrollViewer? _galleryScroll;
    private string _galleryCategory = "";      // "" = 全部
    private string _gallerySearch = "";

    // ---------------- 数据 ----------------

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

    /// <summary>工程库页面里的「设计参考」视图：与工程列表互斥显示在同一内容区。</summary>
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
        // 每次都重建：曾出现"缓存字段指向的实例不在视觉树里"（量出来 0x0 但界面有内容，
        // 说明树里有第二份）。重建成本几毫秒，比留着双实例的坑划算。
        if (_galleryPanel != null)
        {
            if (_galleryPanel.Parent is Panel oldParent) oldParent.Children.Remove(_galleryPanel);
            _galleryPanel = null;
            _galleryCards = null;
            _galleryChips = null;
            _galleryCount = null;
        }
        BuildGalleryPanel(index);
        LibraryContent.Visibility = Visibility.Collapsed;   // 工程列表让位（同一内容区）
        _galleryPanel!.Visibility = Visibility.Visible;
        RefreshGallery();
    }

    private void HideDesignGallery()
    {
        if (_galleryPanel != null) _galleryPanel.Visibility = Visibility.Collapsed;
        LibraryContent.Visibility = Visibility.Visible;
    }

    // ---------------- 面板构建（挂在工程库页面的内容区里） ----------------

    private void BuildGalleryPanel(DesignIndex index)
    {
        var root = new Grid
        {
            Margin = new Thickness(28, 0, 28, 8),
            // 建的时候就可见：先 Collapsed 再加进树、随后改 Visible，
            // 在"手动 Measure/Arrange"的离屏渲染路径下不会重新测量（实测 0x0）。
            Visibility = Visibility.Visible,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 标题行
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // chips + 搜索框
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- 标题行：返回 + 说明 + 搜索 ----
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var back = new Button
        {
            Content = "← 返回工程库",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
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
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
        });
        titlePanel.Children.Add(new TextBlock
        {
            // 说明必须短：这一行和搜索框同排，文字一长就把搜索框挤出可视区
            //（用户反馈"搜索框都看不出、没对齐"就是这个）。
            Text = $"{index.Items.Count} 个产品设计系统 · 点卡片取规则或复制提示词",
            FontSize = 10.5,
            Foreground = (Brush)FindResource("TextDimBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
            ToolTip = $"来源 {index.Source.Repo} @ {index.Source.Commit[..7]}"
                      + $"（{index.Source.License}）",
        });
        Grid.SetColumn(titlePanel, 1);
        head.Children.Add(titlePanel);

        // 搜索框：图标 + 占位提示。放在分类 chip 行右侧（DockPanel），
        // 与卡片区右缘对齐——放标题行会被长说明文字挤到边缘、几乎看不见（用户反馈）。
        // 外层 Border 负责外观（背景/圆角/边框都显式给值）；裸 TextBox 在深色面板上
        // 只剩一个几乎看不见的暗框，用户"看不出是搜索框"就是这个原因。
        var searchBox = new Border
        {
            Width = 208,
            Height = 27,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x2C)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x42, 0x42, 0x50)),
            BorderThickness = new Thickness(1),
        };
        var searchGrid = new Grid();
        var search = new TextBox
        {
            Padding = new Thickness(26, 3, 8, 3),
            FontSize = 12,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)FindResource("TextBrush"),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "按品牌名 / 风格词 / 分类过滤",
        };
        var searchIcon = new TextBlock
        {
            Text = "⌕",
            FontSize = 16,
            Foreground = (Brush)FindResource("TextDimBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 0, 0),
            IsHitTestVisible = false,
        };
        var searchHint = new TextBlock
        {
            Text = "搜索品牌或风格…",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextDimBrush"),
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(26, 0, 0, 0),
            IsHitTestVisible = false,
        };
        searchGrid.Children.Add(search);
        searchGrid.Children.Add(searchIcon);
        searchGrid.Children.Add(searchHint);
        searchBox.Child = searchGrid;
        search.TextChanged += (_, _) =>
        {
            searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _gallerySearch = search.Text.Trim();
            RefreshGallery();
        };
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        // 搜索框不单独占行：放进 chips 的 WrapPanel（这个容器一定会测量每个子元素）。
        // 之前试过标题行 Auto 列、独占一行、DockPanel——都被 Arrange 成 0x0，
        // 只有 WrapPanel 里的元素尺寸正常（chips 本身就是这么显示出来的）。
        searchBox.Margin = new Thickness(0, 0, 6, 6);
        searchBox.VerticalAlignment = VerticalAlignment.Center;

        // ---- 分类 chips（中文） ----
        _galleryChips = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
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
                foreach (var c in _galleryChips!.Children)
                    if (c is System.Windows.Controls.Primitives.ToggleButton tb)
                        tb.IsChecked = (string)tb.Tag == value;
                RefreshGallery();
            };
            _galleryChips.Children.Add(chip);
        }
        AddChip("全部", "");
        foreach (var item in index.Items)
        {
            if (_galleryChips.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()
                .Any(b => (string)b.Tag == item.Category)) continue;
            AddChip(item.CategoryZh, item.Category);
        }
        _galleryChips.Children.Add(searchBox);
        Grid.SetRow(_galleryChips, 1);
        root.Children.Add(_galleryChips);

        // ---- 卡片区：只允许竖向滚动 ----
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,   // 只竖向，不许左右滑
            Padding = new Thickness(0, 0, 6, 0),
        };
        _galleryScroll = scroll;
        // 窗口变宽/变窄时重算列数（卡片宽度由 Star 列自动铺满，不用手算）
        int lastCols = 0;
        scroll.SizeChanged += (_, _) =>
        {
            int cols = TargetColumns();
            if (cols != lastCols && _galleryCards != null)
            {
                lastCols = cols;
                RefreshGallery();   // 重建网格（列数变了）
            }
        };
        var stack = new StackPanel();
        _galleryCount = new TextBlock
        {
            FontSize = 11,
            Foreground = (Brush)FindResource("TextDimBrush"),
            Margin = new Thickness(2, 0, 0, 6),
        };
        stack.Children.Add(_galleryCount);
        _galleryCards = new StackPanel();
        stack.Children.Add(_galleryCards);
        scroll.Content = stack;
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        // 挂在工程库页面的内容格（与 LibraryContent 同格互斥）
        var host = (Grid)LibraryContent.Parent;
        Grid.SetRow(root, Grid.GetRow(LibraryContent));
        Grid.SetRowSpan(root, Grid.GetRowSpan(LibraryContent));
        host.Children.Add(root);
        _galleryPanel = root;

        if (_galleryChips.Children.Count > 0 &&
            _galleryChips.Children[0] is System.Windows.Controls.Primitives.ToggleButton first)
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
                    || i.CategoryZh.Contains(_gallerySearch, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        _galleryCount.Text = filtered.Count == 0
            ? "没有匹配的设计系统"
            : $"{filtered.Count} 个设计系统"
              + (_galleryCategory.Length > 0 ? $"，分类「{ViewZh(filtered[0].Category)}」" : "");

        _galleryCards.Children.Clear();
        int cols = TargetColumns();
        string? lastCategory = null;
        Grid? grid = null;
        int row = 0, col = 0;
        foreach (var item in filtered)
        {
            if (item.Category != lastCategory)
            {
                lastCategory = item.Category;
                if (_galleryCategory.Length == 0)
                {
                    _galleryCards.Children.Add(new TextBlock
                    {
                        Text = item.CategoryZh,
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)FindResource("TextDimBrush"),
                        Margin = new Thickness(2, 10, 0, 6),
                    });
                }
                // 每个分类一个 Grid：cols 个 Star 列 → 卡片自动均分铺满，
                // 不靠"事后算宽度"（那种做法首次布局/离屏渲染时算不出来，会留空或被裁）。
                grid = new Grid { Margin = new Thickness(0, 0, 0, 0) };
                for (int c = 0; c < cols; c++)
                    grid.ColumnDefinitions.Add(new ColumnDefinition
                    {
                        Width = new GridLength(1, GridUnitType.Star),
                    });
                _galleryCards.Children.Add(grid);
                row = 0;
                col = 0;
            }
            var card = BuildDesignCard(item);
            Grid.SetRow(card, row);
            Grid.SetColumn(card, col);
            grid!.Children.Add(card);
            if (grid.RowDefinitions.Count <= row)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            col++;
            if (col >= cols) { col = 0; row++; }
        }
    }

    /// <summary>每行放几张：按可用宽度算（未布局时给 6），卡片在 Star 列里自动铺满。</summary>
    private int TargetColumns()
    {
        double avail = _galleryScroll?.ViewportWidth ?? 0;
        if (avail < 240) avail = _galleryScroll?.ActualWidth ?? 0;
        if (avail < 240) return 6;
        return Math.Max(2, (int)((avail + 10) / 178));
    }

    private string ViewZh(string category)
        => _designIndex?.Items.FirstOrDefault(i => i.Category == category)?.CategoryZh ?? category;

    /// <summary>取色，失败给中性灰（DESIGN.md 的色值格式略有差异）。</summary>
    private static Color ParseColor(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    /// <summary>按亮度判断深浅，决定迷你界面里的文字/线条用什么颜色。</summary>
    private static bool IsDark(Color c) => (c.R * 0.299 + c.G * 0.587 + c.B * 0.114) < 140;

    /// <summary>
    /// 卡片：用该设计的色板画一个迷你界面（标题条 / 正文行 / 按钮），下面一排小圆点
    /// 展示主题色，再下面是品牌名与分类。不依赖截图，永远清晰。
    /// </summary>
    private Border BuildDesignCard(DesignSystemItem item)
    {
        var primary = ParseColor(item.Colors.ElementAtOrDefault(0) ?? "#5E6AD2",
                                 Color.FromRgb(0x5E, 0x6A, 0xD2));
        var secondary = ParseColor(item.Colors.ElementAtOrDefault(1) ?? "#8A8A94",
                                   Color.FromRgb(0x8A, 0x8A, 0x94));
        var surface = ParseColor(item.Colors.ElementAtOrDefault(2) ?? "#1B1B20",
                                 Color.FromRgb(0x1B, 0x1B, 0x20));
        var onSurface = IsDark(surface) ? Colors.White : Color.FromRgb(0x18, 0x18, 0x1C);

        // 迷你界面：底色 = 第三个色（通常是背景/表面），标题条与按钮用主色
        var preview = new Border
        {
            Height = 88,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(surface),
            Padding = new Thickness(9, 8, 9, 8),
        };
        var pv = new StackPanel();
        var topRow = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < 3; i++)
            topRow.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 5,
                Height = 5,
                Margin = new Thickness(0, 0, 3, 0),
                Fill = new SolidColorBrush(Color.FromArgb(0x66, onSurface.R, onSurface.G, onSurface.B)),
            });
        pv.Children.Add(topRow);
        pv.Children.Add(new Border
        {
            Height = 7,
            Width = 62,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 7, 0, 0),
            Background = new SolidColorBrush(primary),
        });
        for (int i = 0; i < 2; i++)
            pv.Children.Add(new Border
            {
                Height = 4,
                Width = i == 0 ? 108 : 84,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 5, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb((byte)(i == 0 ? 0xAA : 0x66),
                    secondary.R, secondary.G, secondary.B)),
            });
        pv.Children.Add(new Border
        {
            Height = 13,
            Width = 40,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 8, 0, 0),
            Background = new SolidColorBrush(primary),
        });
        preview.Child = pv;

        // 主题色小圆点
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(1, 7, 0, 0) };
        foreach (var hex in item.Colors.Take(5))
        {
            dots.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(0, 0, 4, 0),
                Fill = new SolidColorBrush(ParseColor(hex, Color.FromRgb(0x44, 0x44, 0x4C))),
                Stroke = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
                StrokeThickness = 1,
                ToolTip = hex,
            });
        }

        var panel = new StackPanel();
        panel.Children.Add(preview);
        panel.Children.Add(dots);
        panel.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
            Margin = new Thickness(0, 7, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(new TextBlock
        {
            Text = item.CategoryZh + (item.Font.Length > 0 ? "　·　" + item.Font : ""),
            FontSize = 10,
            Foreground = (Brush)FindResource("TextDimBrush"),
            Opacity = 0.8,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var card = new Border
        {
            // 不设 Width：由外层 Grid 的 Star 列拉伸铺满（用户要求"拉宽不留空当"）
            Margin = new Thickness(0, 0, 10, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(9),
            CornerRadius = new CornerRadius(7),
            Background = (Brush)FindResource("Panel2Brush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = panel,
            Tag = "design-card",     // 供测试与调试识别（宽度是动态的，不能靠宽度数卡片）
            ToolTip = item.Tagline + "（点击查看规则 / 复制提示词）",
        };
        card.MouseLeftButtonUp += (_, _) => ShowDesignDetail(item);
        return card;
    }

    // ---------------- 详情浮层 ----------------

    private void ShowDesignDetail(DesignSystemItem item)
    {
        var dim = (Brush)FindResource("TextDimBrush");
        var text = (Brush)FindResource("TextBrush");

        var body = new StackPanel { Width = 580 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = "　" + item.CategoryZh,
            FontSize = 11.5,
            Foreground = dim,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 2),
        });
        body.Children.Add(titleRow);
        body.Children.Add(new TextBlock
        {
            Text = item.Tagline,
            FontSize = 11.5,
            Foreground = dim,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        });

        body.Children.Add(Views.ModalShell.Section("配色与字体"));
        var swatchRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var hex in item.Colors)
        {
            var col = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            col.Children.Add(new Border
            {
                Width = 64,
                Height = 32,
                CornerRadius = new CornerRadius(4),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 3),
                Background = new SolidColorBrush(ParseColor(hex, Color.FromRgb(0x33, 0x33, 0x33))),
            });
            col.Children.Add(new TextBlock { Text = hex, FontSize = 10, Foreground = dim });
            swatchRow.Children.Add(col);
        }
        if (item.Font.Length > 0)
        {
            swatchRow.Children.Add(new TextBlock
            {
                Text = "字体：" + item.Font,
                FontSize = 12,
                Foreground = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            });
        }
        body.Children.Add(swatchRow);

        if (item.Dos.Count > 0)
        {
            body.Children.Add(Views.ModalShell.Section("Do's & Don'ts（节选）"));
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

        // 提示词两段式：带 MCP 让 AI 自己查库；不带 MCP 把 tokens 内联——没接 MCP 也能用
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

        var panel = new StackPanel();
        panel.Children.Add(body);
        panel.Children.Add(new TextBlock
        {
            Text = "复制提示词后粘贴给你的 AI：带 MCP 的版本会让它自己读取完整设计规则；"
                 + "不带 MCP 的版本已把配色/字体/约束写进提示词，任意 AI 都能直接用。",
            FontSize = 10.5,
            Foreground = dim,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
        });

        // 关闭按钮的窗口引用晚绑（回调定义在 Create 之前）
        Window? dlg = null;
        panel.Children.Add(Views.ModalShell.Buttons(
            ("复制（不带 MCP）", false, () => CopyToClipboard(promptPlain, "提示词已复制（可直接粘贴给任意 AI）")),
            ("复制（带 MCP）", false, () => CopyToClipboard(promptWithMcp, "提示词已复制（AI 会自己调 get_design_system 取规则）")),
            ("关闭", true, () => dlg?.Close())));

        dlg = Views.ModalShell.Create(this, "设计参考 · " + item.Name, 660, panel);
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
