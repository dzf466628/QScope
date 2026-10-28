// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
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

        // 缩略图：按该品牌的 typography / radius 令牌渲染（BuildCardThumb），
        // 不再是"三色带 + 通用形状"——不同品牌的字号/字重/圆角差别能看出来。
        var preview = BuildCardThumb(item);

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
            // 不设 ToolTip：悬停会同时弹出悬浮放大层，两个浮层叠在一起互相遮挡（用户反馈）
        };
        card.MouseLeftButtonUp += (_, _) => ShowDesignDetail(item);
        AttachDesignHover(card, item);   // 悬浮 380ms → 放大层 + 引导线标注
        return card;
    }

    // ---------------- 详情浮层 ----------------

    private void ShowDesignDetail(DesignSystemItem item)
    {
        HideDesignHover();          // 点开详情时收起悬浮层，别让 Popup 浮在模态窗下面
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

        // 官网：只放在详情里（卡片上不显示），点了用默认浏览器打开
        if (item.Url.Length > 0)
        {
            var link = new TextBlock
            {
                Text = "官网 " + item.Url + " ↗",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("AccentLightBrush"),
                Cursor = System.Windows.Input.Cursors.Hand,
                Margin = new Thickness(0, 5, 0, 0),
                ToolTip = "在浏览器中打开 https://" + item.Url,
            };
            link.MouseLeftButtonUp += (_, _) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "https://" + item.Url,
                        UseShellExecute = true,
                    });
                }
                catch (Exception ex)
                {
                    AppendLog("打开官网失败：" + ex.Message);
                }
            };
            body.Children.Add(link);
        }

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

// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
//
// 设计参考的预览渲染 + 悬浮放大层。
//
// 为什么自己画而不截图：缩略图里每个元素的坐标都是我定的，引导线可以直接算出来
// （截图方案得去量真实控件，既慢又容易错位）。代价是"只能近似"——字号/字重/字距/
// 圆角按 DESIGN.md 的令牌等比缩小，字体本身用系统回退（商业字体不能随包分发）。

public partial class MainWindow
{
    private Popup? _designPopup;
    private DispatcherTimer? _designHoverTimer;
    private DispatcherTimer? _designLeaveTimer;
    private FrameworkElement? _designHoverSource;

    /// <summary>
    /// 字体族回退：DESIGN.md 里的字体多是商业授权（Copernicus / SF Pro / Styrene…），
    /// 不能随包分发，这里按字形特征映射到系统里最接近的族。
    /// 卡片上始终标注真实字体名，缩略图只是"气质近似"。
    /// </summary>
    private static FontFamily ResolveFont(string name, bool mono = false)
    {
        var raw = (name ?? "").ToLowerInvariant();
        if (mono || raw.Contains("mono") || raw.Contains("code"))
            return new FontFamily("Consolas, Cascadia Mono, Courier New");
        if (raw.Contains("serif") || raw.Contains("copernicus") || raw.Contains("tiempos")
            || raw.Contains("editorial") || raw.Contains("canela") || raw.Contains("gt super")
            || raw.Contains("publico") || raw.Contains("lyon"))
            return new FontFamily("Georgia, Times New Roman, serif");
        return new FontFamily("Segoe UI, Inter, Arial");
    }

    /// <summary>
    /// 基准预览画布（320×190）：按该品牌的令牌画一个迷你界面。
    /// 卡片里用 Viewbox 缩到 88 高；悬浮层里 1:1 显示并叠加引导线。
    /// </summary>
    private FrameworkElement BuildPreviewCore(DesignSystemItem item)
    {
        var primary = ParseColor(item.Colors.ElementAtOrDefault(0) ?? "#5E6AD2",
                                 Color.FromRgb(0x5E, 0x6A, 0xD2));
        var secondary = ParseColor(item.Colors.ElementAtOrDefault(1) ?? "#8A8A94",
                                   Color.FromRgb(0x8A, 0x8A, 0x94));
        var surface = ParseColor(item.Colors.ElementAtOrDefault(2) ?? "#1B1B20",
                                 Color.FromRgb(0x1B, 0x1B, 0x20));
        var onSurface = IsDark(surface) ? Colors.White : Color.FromRgb(0x18, 0x18, 0x1C);
        var mute = Color.FromArgb(0xB0, onSurface.R, onSurface.G, onSurface.B);

        var canvas = new Canvas { Width = 320, Height = 190 };
        var bg = new Border
        {
            Width = 320,
            Height = 190,
            CornerRadius = new CornerRadius(Math.Min(item.CardRadius, 16)),
            Background = new SolidColorBrush(surface),
        };
        Canvas.SetLeft(bg, 0);
        Canvas.SetTop(bg, 0);
        canvas.Children.Add(bg);

        // 窗口圆点
        for (int i = 0; i < 3; i++)
        {
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = new SolidColorBrush(Color.FromArgb(0x55, onSurface.R, onSurface.G, onSurface.B)),
            };
            Canvas.SetLeft(dot, 24 + i * 11);
            Canvas.SetTop(dot, 14);
            canvas.Children.Add(dot);
        }

        // 标题：字号/字重/字距按 DESIGN.md 的 heading 级等比缩小
        var heading = new TextBlock
        {
            Text = item.Name,
            FontFamily = ResolveFont(item.HeadingFont),
            FontSize = Math.Clamp(item.HeadingSize * 0.34, 13, 30),
            FontWeight = FontWeight.FromOpenTypeWeight(
                (int)Math.Clamp(item.HeadingWeight, 100, 900)),
            Foreground = new SolidColorBrush(onSurface),
            // WPF 的 TextBlock 没有字距属性（那是 UWP/WinUI 的），
            // 所以 DESIGN.md 里的 letterSpacing 只用于标注文字，不参与缩略图渲染。
        };
        Canvas.SetLeft(heading, 24);
        Canvas.SetTop(heading, 32);
        canvas.Children.Add(heading);

        // 正文两行（用辅色/降低不透明度表现层级）
        double bodySize = Math.Clamp(item.BodySize * 0.55, 7, 11);
        for (int i = 0; i < 2; i++)
        {
            var line = new Border
            {
                Width = i == 0 ? 168 : 130,
                Height = Math.Max(3, bodySize * 0.45),
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromArgb((byte)(i == 0 ? 0x9A : 0x55),
                    mute.R, mute.G, mute.B)),
            };
            Canvas.SetLeft(line, 24);
            Canvas.SetTop(line, 78 + i * 16);
            canvas.Children.Add(line);
        }

        // 按钮：圆角用 radius.md，填充主色
        var button = new Border
        {
            Width = 84,
            Height = 26,
            CornerRadius = new CornerRadius(Math.Clamp(item.ButtonRadius * 0.9, 2, 13)),
            Background = new SolidColorBrush(primary),
        };
        var btnText = new TextBlock
        {
            Text = "Button",
            FontFamily = ResolveFont(item.HeadingFont),
            FontSize = 8,
            FontWeight = FontWeights.Medium,
            Foreground = new SolidColorBrush(IsDark(primary) ? Colors.White : Color.FromRgb(0x10, 0x10, 0x12)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Child = btnText;
        Canvas.SetLeft(button, 24);
        Canvas.SetTop(button, 132);
        canvas.Children.Add(button);

        // 一个小卡片块（体现 radius.lg 与辅色）
        var chip = new Border
        {
            Width = 74,
            Height = 26,
            CornerRadius = new CornerRadius(Math.Clamp(item.CardRadius * 0.8, 3, 14)),
            Background = new SolidColorBrush(Color.FromArgb(0x30, secondary.R, secondary.G, secondary.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, secondary.R, secondary.G, secondary.B)),
            BorderThickness = new Thickness(1),
        };
        Canvas.SetLeft(chip, 118);
        Canvas.SetTop(chip, 132);
        canvas.Children.Add(chip);

        return canvas;
    }

    /// <summary>卡片的缩略图：把基准画布等比缩进 88 高的区域。</summary>
    private FrameworkElement BuildCardThumb(DesignSystemItem item)
        => new Viewbox
        {
            Height = 88,
            Stretch = Stretch.UniformToFill,
            Child = BuildPreviewCore(item),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

    // ---------------- 悬浮放大层（动效 + 引导线） ----------------

    private void AttachDesignHover(FrameworkElement card, DesignSystemItem item)
    {
        card.MouseEnter += (_, _) =>
        {
            _designHoverSource = card;
            _designLeaveTimer?.Stop();
            _designHoverTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            _designHoverTimer.Stop();
            _designHoverTimer.Tick -= HoverTimerTick;
            _designHoverTimer.Tick += HoverTimerTick;
            _designHoverTimer.Start();
        };
        card.MouseLeave += (_, _) =>
        {
            _designHoverTimer?.Stop();
            // 留一点时间让鼠标移进浮层本身（浮层不抢焦点，但用户可能想看细节）
            _designLeaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _designLeaveTimer.Stop();
            _designLeaveTimer.Tick -= LeaveTimerTick;
            _designLeaveTimer.Tick += LeaveTimerTick;
            _designLeaveTimer.Start();
        };

        void HoverTimerTick(object? s, EventArgs e)
        {
            _designHoverTimer?.Stop();
            ShowDesignHover(card, item);
        }

        void LeaveTimerTick(object? s, EventArgs e)
        {
            _designLeaveTimer?.Stop();
            if (_designHoverSource == card && !(card.IsMouseOver))
                HideDesignHover();
        }
    }

    private void HideDesignHover()
    {
        if (_designPopup != null) _designPopup.IsOpen = false;
        _designHoverSource = null;
    }

    /// <summary>
    /// 弹出放大层：左边 1:1 预览，右边引导线 + 规范标注。
    ///
    /// 坐标的关键：预览与引导线画在**同一个 Canvas** 上（预览在 0,0），起点直接用
    /// 预览内元素坐标——曾经把两者放在并排的两个容器里，起点被当成第二个容器的坐标，
    /// 线就指到了预览内部、文字压住卡片。
    ///
    /// 动效（用户要求"从缩略图处放大，然后右侧延伸出标注"）：
    /// 预览先 scale 0.9→1 弹入，随后 5 条标注按 70ms 间隔依次淡入——
    /// 用"逐条淡入"而不是"宽度裁剪"，是因为线要跨到预览内部，裁剪方案会把起点裁掉。
    /// </summary>
    private void ShowDesignHover(FrameworkElement card, DesignSystemItem item)
    {
        var dim = (Brush)FindResource("TextDimBrush");
        var text = (Brush)FindResource("TextBrush");
        var accent = (Brush)FindResource("AccentLightBrush");

        const double canvasW = 560;        // 预览 320 + 标注区 240（右侧别留空）
        const double textX = 352;
        const double labelW = canvasW - textX - 8;

        var stage = new Canvas { Width = canvasW, Height = 190 };

        // 预览（基准画布 320×190）放在左上角，坐标即预览内坐标
        var preview = BuildPreviewCore(item);
        Canvas.SetLeft(preview, 0);
        Canvas.SetTop(preview, 0);
        preview.RenderTransformOrigin = new Point(0.5, 0.5);
        preview.RenderTransform = new ScaleTransform(0.9, 0.9);
        stage.Children.Add(preview);

        // 每条标注包成一组（线 + 端点 + 文字），便于逐条淡入
        var groups = new List<UIElement>();
        void Leader(double anchorX, double anchorY, double labelY, string label, Brush brush)
            => LeaderContent(anchorX, anchorY, labelY, Text(label, brush), brush);

        TextBlock Text(string label, Brush brush) => new()
        {
            Text = label,
            FontSize = 9.5,
            Foreground = brush,
            Width = labelW,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 13,
        };

        void LeaderContent(double anchorX, double anchorY, double labelY,
                           FrameworkElement content, Brush brush)
        {
            var group = new Canvas { Width = canvasW, Height = 190 };
            var geometry = new PathGeometry(new[]
            {
                new PathFigure(new Point(anchorX, anchorY), new[]
                {
                    new LineSegment(new Point(anchorX + 14, anchorY), true),
                    new LineSegment(new Point(anchorX + 34, labelY), true),
                    new LineSegment(new Point(textX - 8, labelY), true),
                }, false),
            });
            group.Children.Add(new System.Windows.Shapes.Path
            {
                Stroke = brush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 2 },
                Data = geometry,
            });
            var dot = new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Fill = brush };
            Canvas.SetLeft(dot, anchorX - 2);
            Canvas.SetTop(dot, anchorY - 2);
            group.Children.Add(dot);
            Canvas.SetLeft(content, textX);
            Canvas.SetTop(content, labelY - 6);
            group.Children.Add(content);
            group.Opacity = 0;
            stage.Children.Add(group);
            groups.Add(group);
        }

        // 锚点对应 BuildPreviewCore 里的元素：容器左上圆角 (8,10)；标题 (24,32) 右缘 110、
        // 中线 43；正文第一行 (24,78) 右缘 200；按钮 (24,132) 右缘 116、中线 145；色板取右下空白。
        string hFont = item.HeadingFont.Length > 0 ? item.HeadingFont : "（未标注）";
        double cardRadius = item.CardRadius;

        Leader(110, 43, 24,
            $"标题\n{hFont} · {item.HeadingSize:0}px / {item.Typography?.Heading?.LineHeight}"
            + $" · w{item.HeadingWeight:0}",
            accent);
        Leader(312, 12, 60,
            $"容器 · radius {cardRadius:0}px　背景 {item.Colors.ElementAtOrDefault(2)}",
            dim);
        Leader(200, 80, 96,
            $"正文 {item.BodySize:0}px / {item.Typography?.Body?.LineHeight}"
            + $" · {item.Colors.ElementAtOrDefault(1)}",
            dim);
        Leader(116, 145, 132,
            $"按钮 · radius {item.ButtonRadius:0}px · {item.Colors.ElementAtOrDefault(0)}",
            dim);
        // 色板：不显示色号，用一个长条展示三色均分（用户要求"长方形颜色图标，三个主色均分"）
        var swatchRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Width = labelW,
        };
        swatchRow.Children.Add(new TextBlock
        {
            Text = "色板",
            FontSize = 9.5,
            Foreground = dim,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        var swatchBar = new Grid { Width = 132, Height = 14 };
        for (int i = 0; i < 3; i++)
        {
            swatchBar.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star),
            });
            var seg = new Border
            {
                Background = new SolidColorBrush(ParseColor(
                    item.Colors.ElementAtOrDefault(i) ?? "#333333", Color.FromRgb(0x33, 0x33, 0x33))),
            };
            Grid.SetColumn(seg, i);
            swatchBar.Children.Add(seg);
        }
        // 细白边让浅色段在深底上也有边界
        var swatchFrame = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = swatchBar,
        };
        swatchRow.Children.Add(swatchFrame);
        LeaderContent(312, 178, 168, swatchRow, dim);

        var headRow = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        headRow.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
        });
        headRow.Children.Add(new TextBlock
        {
            Text = item.CategoryZh + (item.Url.Length > 0 ? "　·　" + item.Url : ""),
            FontSize = 10,
            Foreground = dim,
        });

        // 背景必须实色：AllowsTransparency=true 的 Popup 里，Border 没背景就整块透明
        var shell = new Border
        {
            Background = (Brush)FindResource("BgBrush"),
            CornerRadius = new CornerRadius(8),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 12),
            Child = new StackPanel { Children = { headRow, stage } },
            RenderTransformOrigin = new Point(0, 0.5),
        };
        shell.RenderTransform = new ScaleTransform(0.96, 0.96);
        shell.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 18,
            ShadowDepth = 3,
            Opacity = 0.45,
            Color = Colors.Black,
        };

        // 鼠标移进浮层本身时取消关闭计时——不然想仔细看细节它就闪没了
        shell.MouseEnter += (_, _) => _designLeaveTimer?.Stop();
        shell.MouseLeave += (_, _) =>
        {
            _designLeaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _designLeaveTimer.Stop();
            _designLeaveTimer.Tick -= LeaveFromPopupTick;
            _designLeaveTimer.Tick += LeaveFromPopupTick;
            _designLeaveTimer.Start();

            void LeaveFromPopupTick(object? s2, EventArgs e2)
            {
                _designLeaveTimer?.Stop();
                if (!shell.IsMouseOver && !(card.IsMouseOver)) HideDesignHover();
            }
        };

        var popup = new Popup
        {
            PlacementTarget = card,
            Placement = PlacementMode.Right,
            HorizontalOffset = 10,
            VerticalOffset = -8,
            AllowsTransparency = true,
            StaysOpen = true,
            PopupAnimation = PopupAnimation.None,
            Child = shell,
        };
        if (_designPopup != null) _designPopup.IsOpen = false;
        _designPopup = popup;
        popup.IsOpen = true;

        // ---- 动效：整体淡入 → 预览放大 → 标注逐条从右侧延伸出来 ----
        var ease = new System.Windows.Media.Animation.CubicEase
        {
            EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut,
        };
        shell.BeginAnimation(OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        var shellScale = (ScaleTransform)shell.RenderTransform;
        shellScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0.96, 1,
                TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        shellScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0.96, 1,
                TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });

        var previewScale = (ScaleTransform)preview.RenderTransform;
        previewScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0.9, 1,
                TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        previewScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0.9, 1,
                TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });

        for (int i = 0; i < groups.Count; i++)
        {
            var anim = new System.Windows.Media.Animation.DoubleAnimation(0, 1,
                TimeSpan.FromMilliseconds(150))
            {
                BeginTime = TimeSpan.FromMilliseconds(140 + i * 70),
                EasingFunction = ease,
            };
            groups[i].BeginAnimation(OpacityProperty, anim);
        }
    }
}
