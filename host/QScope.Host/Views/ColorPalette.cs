// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 取色器的调色板数据与「我的颜色」持久化。
///
/// 色板按色相分行（灰阶 → 暖色 → 粉紫 → 蓝绿），移植自 dudu-craft 的
/// code/app/color_picker.py；那边是 PyQt，这边只复用数据与排列规则。
/// 用户色存 %APPDATA%\QScope\colors.json，最多 20 个，原子写。
/// </summary>
public static class ColorPalette
{
    public const int MaxUserColors = 20;

    /// <summary>默认 40 色：10 列 × 4 行，按色相分组。</summary>
    public static readonly string[] DefaultColors =
    {
        "#0D0D0D", "#3A3A3A", "#5C5C5C", "#8A8A8A", "#B8B8B8", "#D9D9D9", "#F2F2F2", "#FFFFFF", "#F5E6D3", "#E8C9A0",
        "#E0603A", "#F07A2A", "#F5A623", "#FFC94A", "#FFE066", "#F7E7A1", "#C9D96B", "#8FBF3F", "#4FA83D", "#1F7A3A",
        "#F4B8C1", "#F27A9A", "#E8477C", "#C42C6B", "#8E1F55", "#E6D5F2", "#B99AE0", "#8A6BD1", "#5B45B0", "#332A7A",
        "#BFE6F2", "#7FCBE8", "#39A9DB", "#1D6FB8", "#10305C", "#C9F2E4", "#6FD9BE", "#2BB08C", "#157A63", "#0B4A3C",
    };

    /// <summary>测试用：指到临时文件，避免污染真实 %APPDATA%。</summary>
    public static string? ConfigPathOverride { get; set; }

    public static string ConfigPath => ConfigPathOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QScope", "colors.json");

    public static IReadOnlyList<string> LoadUserColors()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return Array.Empty<string>();
            string json = File.ReadAllText(ConfigPath);
            var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("custom", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();
            var result = new List<string>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                string hex = ColorUtil.Normalize(item.GetString());
                if (!result.Contains(hex)) result.Add(hex);
                if (result.Count >= MaxUserColors) break;
            }
            return result;
        }
        catch (IOException) { return Array.Empty<string>(); }
        catch (JsonException) { return Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>原子写：半个 JSON 会让整块“我的颜色”退回默认，色板丢了不算大事。</summary>
    public static void SaveUserColors(IEnumerable<string> colors)
    {
        try
        {
            var list = colors.Select(c => ColorUtil.Normalize(c))
                             .Where(c => !string.IsNullOrEmpty(c))
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .Take(MaxUserColors).ToList();
            string path = ConfigPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new { custom = list }));
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { /* 存不下只是下次少几个自定义色，不打扰用户 */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>把当前色加入「我的颜色」；已存在则不重复，返回是否发生变化。</summary>
    public static bool Remember(Color color)
    {
        string hex = ColorUtil.ToHex(color);
        var list = LoadUserColors().ToList();
        if (list.Contains(hex, StringComparer.OrdinalIgnoreCase)) return false;
        list.Insert(0, hex);
        SaveUserColors(list);
        return true;
    }
}
