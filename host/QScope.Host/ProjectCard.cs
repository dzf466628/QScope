// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QScope.Host.Services;

namespace QScope.Host;

/// <summary>
/// 首页工程卡片的数据。纯展示层，从 ProjectRecord 派生，不参与持久化。
/// 卡片的颜色靠 XAML 里的 DataTrigger 按 Kind 分支，这里只出文字。
/// </summary>
public sealed class ProjectCard
{
    public ProjectRecord Record { get; }

    public ProjectCard(ProjectRecord record)
    {
        Record = record;
        ThumbSource = LoadThumb(ProjectStore.ThumbnailPath(record.Path));
        BadgeBrush = CreateBrush(ArchitectureRegistry.BadgeColorFor(record.Kind));
    }

    /// <summary>徽标底色，来自功能包清单；未知架构用中性灰。</summary>
    public Brush BadgeBrush { get; }

    private static Brush CreateBrush(string hex)
    {
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        catch
        {
            return new SolidColorBrush(Color.FromRgb(0x5F, 0x5E, 0x5A));
        }
    }

    public string Name => Record.DisplayName;

    /// <summary>
    /// 卡片左上角的类型徽章。文字来自功能包清单（`arch.json` 的 badge），
    /// 新增架构包不需要回来加 case；只有安卓还没成包，暂时由主壳兜底。
    /// </summary>
    public string KindLabel => ArchitectureRegistry.BadgeFor(Record.Kind)
        ?? (Record.Kind switch
        {
            "android" => "Android",
            "wpf" => "WPF",
            "web" => "HTML",
            "pyqt" or "" or null => "PyQt",
            _ => Record.Kind,
        });

    public string PathText => Record.Path;

    /// <summary>"204 控件 · 6 窗口" / "215 节点"；还没收过树时为空。</summary>
    public string StatText
    {
        get
        {
            // Android 的树来自设备而不是工程快照，工程库没有可显示的规模统计
            if (Record.Kind == "android") return "";
            if (Record.Kind == "web")
                return Record.Stats.Nodes > 0 ? $"{Record.Stats.Nodes} 个节点" : "";
            return Record.Stats.Widgets > 0
                ? $"{Record.Stats.Widgets} 控件 · {Record.Stats.Windows} 窗口"
                : "";
        }
    }

    public string LastText => Humanize(Record.LastOpened);

    public bool Pinned => Record.Pinned;

    /// <summary>置顶按钮的提示文案（会随状态变）。</summary>
    public string PinHint => Record.Pinned ? "取消置顶" : "置顶";

    public ImageSource? ThumbSource { get; }

    /// <summary>没有缩略图时卡片上显示的占位文字。</summary>
    public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();

    public bool HasThumb => ThumbSource != null;

    /// <summary>
    /// 占位文字的可见性。直接在 VM 里算成 Visibility，XAML 就不需要布尔转可见性的转换器。
    /// </summary>
    public Visibility PlaceholderVisibility
        => ThumbSource == null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// 读缩略图。必须 OnLoad 全量读进内存 + Freeze：
    /// 否则 BitmapImage 会持有文件句柄，下次覆盖这张图会失败。
    /// </summary>
    private static ImageSource? LoadThumb(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static string Humanize(DateTime t)
    {
        if (t == default) return "从未打开";
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "刚刚";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} 分钟前";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} 小时前";
        if (d.TotalDays < 2) return "昨天";
        if (d.TotalDays < 30) return $"{(int)d.TotalDays} 天前";
        return t.ToString("yyyy-MM-dd");
    }
}
