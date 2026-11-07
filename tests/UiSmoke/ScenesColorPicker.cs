// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Media;
using QScope.Host.Views;

/// <summary>取色器与色板（移植自 dudu-craft color_picker.py）的离屏验收。</summary>
internal static class ScenesColorPicker
{
    public static void Run()
    {
        // ---- 色板数据 ----
        Ctx.Check("取色器：默认色板 40 色", ColorPalette.DefaultColors.Length == 40,
            ColorPalette.DefaultColors.Length.ToString());
        Ctx.Check("取色器：色板无重复且全部可解析",
            ColorPalette.DefaultColors.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 40
            && ColorPalette.DefaultColors.All(h => ServicesColor.TryParse(h, out _)));

        // ---- 我的颜色：落盘 → 读取 → 去重 → 上限 ----
        string oldOverride = ColorPalette.ConfigPathOverride!;
        string temp = Path.Combine(Path.GetTempPath(), "qscope_colors_" + Guid.NewGuid().ToString("N")[..8] + ".json");
        ColorPalette.ConfigPathOverride = temp;
        try
        {
            ColorPalette.SaveUserColors(new[] { "#ff0000", "#00FF00", "#FF0000" });
            var loaded = ColorPalette.LoadUserColors();
            Ctx.Check("取色器：我的颜色归一化并去重",
                loaded.Count == 2 && loaded[0] == "#FF0000" && loaded[1] == "#00FF00",
                string.Join(",", loaded));
            Ctx.Check("取色器：重复收藏不增长", !ColorPalette.Remember(ColorFrom("#FF0000")));
            Ctx.Check("取色器：新颜色插到最前",
                ColorPalette.Remember(ColorFrom("#0000FF")) && ColorPalette.LoadUserColors()[0] == "#0000FF");
            ColorPalette.SaveUserColors(Enumerable.Range(0, 30).Select(i => $"#{(i * 7 % 256):X2}0000"));
            Ctx.Check("取色器：我的颜色上限 20", ColorPalette.LoadUserColors().Count == 20,
                ColorPalette.LoadUserColors().Count.ToString());
        }
        finally
        {
            ColorPalette.ConfigPathOverride = oldOverride;
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }

        // ---- 对话框：可编辑 Hex / 非法回退 / HSV 同步 ----
        var dlg = new ColorPickerDialog(ColorFrom("#EE335E"));
        var bf = BindingFlags.NonPublic | BindingFlags.Instance;
        var hexBox = (TextBox)typeof(ColorPickerDialog).GetField("_hexBox", bf)!.GetValue(dlg)!;
        var commit = typeof(ColorPickerDialog).GetMethod("CommitHex", bf)!;

        Ctx.Check("取色器：初始颜色正确", dlg.CurrentColor == ColorFrom("#EE335E"),
            dlg.CurrentColor.ToString());

        hexBox.Text = "#00FF00";
        commit.Invoke(dlg, null);
        Ctx.Check("取色器：Hex 可编辑并生效", dlg.CurrentColor == ColorFrom("#00FF00"),
            dlg.CurrentColor.ToString());

        hexBox.Text = "#GGGGGG";
        commit.Invoke(dlg, null);
        Ctx.Check("取色器：非法 Hex 回退且不改色",
            dlg.CurrentColor == ColorFrom("#00FF00") && hexBox.Text == "#00FF00", hexBox.Text);

        var apply = typeof(ColorPickerDialog).GetMethod("ApplyColor", bf)!;
        apply.Invoke(dlg, new object[] { ColorFrom("#3366CC"), true });
        var sv = typeof(ColorPickerDialog).GetField("_sv", bf)!.GetValue(dlg)!;
        var hueProp = sv.GetType().GetProperty("Hue")!;
        double hue = (double)hueProp.GetValue(sv)!;
        Ctx.Check("取色器：改色后 SV/色相同步", hue > 0.5 && hue < 0.7, hue.ToString("0.###"));

        Ctx.Check("取色器：确定前 Selected 不提前变更", dlg.Selected == ColorFrom("#EE335E"),
            dlg.Selected.ToString());

        Ctx.Element("color-01-picker", (System.Windows.FrameworkElement)dlg.Content, 268);

        // ---- 吸管抓屏：BitBlt 路径不依赖 System.Drawing，这里单独钉住 ----
        try
        {
            var pickerType = typeof(ColorPickerDialog).Assembly.GetType("QScope.Host.Views.ScreenColorPicker")!;
            var capture = pickerType.GetMethod("Capture",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            var shot = (System.Windows.Media.Imaging.BitmapSource?)capture.Invoke(
                null, new object[] { 0, 0, 11, 11 });
            Ctx.Check("吸管：BitBlt 抓取 11×11", shot != null
                && shot.PixelWidth == 11 && shot.PixelHeight == 11,
                shot == null ? "null" : $"{shot.PixelWidth}x{shot.PixelHeight}");
        }
        catch (Exception ex)
        {
            Ctx.Check("吸管：BitBlt 抓取 11×11", false, ex.Message);
        }
    }

    private static Color ColorFrom(string hex)
        => ServicesColor.TryParse(hex, out var c) ? c : Colors.White;

    /// <summary>宿主 ColorUtil 的短别名，避免与 System.Windows.Media.Color 名字冲突。</summary>
    private static class ServicesColor
    {
        public static bool TryParse(string text, out Color color)
            => QScope.Host.Services.ColorUtil.TryParse(text, out color);
    }
}
