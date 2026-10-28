// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json.Serialization;

namespace QScope.Host.Models;

/// <summary>
/// 设计系统索引（agent/design-md/index.json）的数据模型。
/// 由 build/extract_design_index.py 在上游库更新时重新生成——运行时不解析 Markdown。
/// </summary>
public sealed class DesignIndex
{
    [JsonPropertyName("source")] public DesignSource Source { get; set; } = new();
    [JsonPropertyName("categories")] public List<string> Categories { get; set; } = new();
    [JsonPropertyName("items")] public List<DesignSystemItem> Items { get; set; } = new();
}

public sealed class DesignSource
{
    [JsonPropertyName("repo")] public string Repo { get; set; } = "";
    [JsonPropertyName("commit")] public string Commit { get; set; } = "";
    [JsonPropertyName("license")] public string License { get; set; } = "";
}

public sealed class DesignSystemItem
{
    [JsonPropertyName("slug")] public string Slug { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("category")] public string Category { get; set; } = "";
    [JsonPropertyName("tagline")] public string Tagline { get; set; } = "";
    [JsonPropertyName("colors")] public List<string> Colors { get; set; } = new();
    [JsonPropertyName("font")] public string Font { get; set; } = "";
    [JsonPropertyName("dos")] public List<string> Dos { get; set; } = new();

    /// <summary>官网（不含 https://，如 claude.ai）；详情卡里可点开。</summary>
    [JsonPropertyName("url")] public string Url { get; set; } = "";

    [JsonPropertyName("typography")] public DesignTypography? Typography { get; set; }
    [JsonPropertyName("radius")] public DesignRadius? Radius { get; set; }

    /// <summary>标题层级的字号（px）；缺失时按 40 处理。</summary>
    public double HeadingSize => ParsePx(Typography?.Heading?.Size) ?? 40;
    public double HeadingWeight => ParseWeight(Typography?.Heading?.Weight) ?? 600;
    public double HeadingLetterSpacing => ParsePx(Typography?.Heading?.LetterSpacing) ?? 0;
    public string HeadingFont =>
        (Typography?.Heading?.Font is { Length: > 0 } f ? f : Font);

    public double BodySize => ParsePx(Typography?.Body?.Size) ?? 16;
    public double BodyLineHeight => ParsePx(Typography?.Body?.LineHeight) ?? 1.5;
    /// <summary>按钮圆角（radius.md），缩略图里按比例缩放使用。</summary>
    public double ButtonRadius => Radius?.Md ?? 8;
    public double CardRadius => Radius?.Lg ?? 12;

    internal static double? ParsePx(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(raw, @"-?\d+(\.\d+)?");
        return m.Success && double.TryParse(m.Value,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static double? ParseWeight(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (double.TryParse(raw.Trim(), out var w)) return w;
        return raw.Trim().ToLowerInvariant() switch
        {
            "bold" => 700, "semibold" => 600, "medium" => 500,
            "regular" or "normal" => 400, "light" => 300,
            _ => null,
        };
    }

    /// <summary>分类中文名（chip 与分组标题都用这个——英文分类名用户看不懂）。</summary>
    public string CategoryZh => Category switch
    {
        "AI & LLM Platforms" => "AI 与模型",
        "Developer Tools & IDEs" => "开发者工具",
        "Backend, Database & DevOps" => "后端与运维",
        "Productivity & SaaS" => "生产力工具",
        "Design & Creative Tools" => "设计工具",
        "Fintech & Crypto" => "金融与加密",
        "E-commerce & Retail" => "电商与零售",
        "Media & Consumer Tech" => "媒体与消费",
        "Automotive" => "汽车",
        "Retro Web · DESIGN.md Nostalgia" => "怀旧网页",
        _ => Category,
    };

    /// <summary>卡片的分类小字（长分类名缩一下，卡片上放不下）。</summary>
    public string CategoryShort => Category switch
    {
        "AI & LLM Platforms" => "AI",
        "Developer Tools & IDEs" => "开发者工具",
        "Backend, Database & DevOps" => "后端 / DevOps",
        "Productivity & SaaS" => "生产力",
        "Design & Creative Tools" => "设计工具",
        "Fintech & Crypto" => "金融 / 加密",
        "E-commerce & Retail" => "电商零售",
        "Media & Consumer Tech" => "媒体 / 消费",
        "Automotive" => "汽车",
        "Retro Web · DESIGN.md Nostalgia" => "怀旧网页",
        _ => Category,
    };
}

public sealed class DesignTypography
{
    [JsonPropertyName("heading")] public DesignTypeLevel? Heading { get; set; }
    [JsonPropertyName("body")] public DesignTypeLevel? Body { get; set; }
}

public sealed class DesignTypeLevel
{
    [JsonPropertyName("font")] public string Font { get; set; } = "";
    [JsonPropertyName("size")] public string Size { get; set; } = "";
    [JsonPropertyName("weight")] public string Weight { get; set; } = "";
    [JsonPropertyName("lineHeight")] public string LineHeight { get; set; } = "";
    [JsonPropertyName("letterSpacing")] public string LetterSpacing { get; set; } = "";
}

public sealed class DesignRadius
{
    [JsonPropertyName("md")] public double Md { get; set; } = 8;
    [JsonPropertyName("lg")] public double Lg { get; set; } = 12;
}
