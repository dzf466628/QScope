// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;

namespace QScope.Host.Services;

/// <summary>按键。只收真正常用的几个，不做成 keycode 表——用不上的键不如不给。</summary>
public enum AndroidKey
{
    Back,
    Home,
    Recents,
    Enter,
    Delete,
    Tab,
}

/// <summary>
/// 驱动设备：输入文本、按键、滑动。
///
/// 这几条都走 `adb shell input`——和真人操作走同一套事件分发，
/// 所以能验证"控件到底接住了没有"，而不是骗自己调了个回调。
///
/// 一个必须说清楚的限制：`input text` **只支持 ASCII**。
/// 中文/emoji 会被系统输入法静默丢弃（不报错，就是不出现），
/// 这是 adb 的老问题，只能靠装 ADBKeyboard 之类的输入法解决。
/// 所以这里对非 ASCII 直接拒绝并说明原因，不让用户白试半天。
/// </summary>
public static class AndroidInput
{
    private static string SerialArg(string? serial)
        => string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";

    /// <summary>按键 → keycode。</summary>
    public static int KeyCode(AndroidKey key) => key switch
    {
        AndroidKey.Back => 4,
        AndroidKey.Home => 3,
        AndroidKey.Recents => 187,
        AndroidKey.Enter => 66,
        AndroidKey.Delete => 67,
        AndroidKey.Tab => 61,
        _ => 4,
    };

    /// <summary>
    /// 转义成 `input text` 能吃的形式。
    /// 空格要写成 `%s`（否则 shell 会把它当参数分隔符）；
    /// shell 元字符前面加反斜杠，避免被设备端 shell 解释掉。
    /// </summary>
    public static string EscapeText(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in text)
        {
            switch (c)
            {
                case ' ': sb.Append("%s"); break;
                case '&': case '<': case '>': case '|': case ';':
                case '(': case ')': case '$': case '`': case '"':
                case '\'': case '\\':
                    sb.Append('\\').Append(c); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>文本里有没有非 ASCII（有就没法用 input text，要明确告诉用户）。</summary>
    public static bool HasNonAscii(string text) => text.Any(c => c > 0x7F);

    /// <summary>往当前焦点输入框里输入文本。</summary>
    public static (bool Ok, string Message) Text(string adb, string? serial, string text)
    {
        if (string.IsNullOrEmpty(text)) return (false, "文本为空");
        if (HasNonAscii(text))
            return (false, "`adb input text` 不支持中文/emoji，会被系统输入法静默丢弃。"
                         + "要在设备上输中文，请安装 ADBKeyboard 并切换为默认输入法。");
        var (code, output) = AndroidBridge.Run(
            adb, $"{SerialArg(serial)}shell input text {EscapeText(text)}", 10000);
        return (code == 0, code == 0 ? $"已输入：{text}" : output);
    }

    /// <summary>一键。</summary>
    public static (bool Ok, string Message) Key(string adb, string? serial, AndroidKey key)
    {
        int code = KeyCode(key);
        var (rc, output) = AndroidBridge.Run(adb, $"{SerialArg(serial)}shell input keyevent {code}", 8000);
        return (rc == 0, rc == 0 ? $"已发送按键 {key}（{code}）" : output);
    }

    /// <summary>
    /// 在 (x,y) 起止的滑动。用同一套 swipe——`input swipe` 是唯一能做拖动/滚动的入口。
    /// </summary>
    public static (bool Ok, string Message) Swipe(string adb, string? serial,
                                                  int x1, int y1, int x2, int y2, int ms = 300)
    {
        var (code, output) = AndroidBridge.Run(
            adb, $"{SerialArg(serial)}shell input swipe {x1} {y1} {x2} {y2} {ms}", 12000);
        return (code == 0, code == 0 ? $"已滑动 ({x1},{y1}) → ({x2},{y2})" : output);
    }

    /// <summary>解析 `wm size` 的输出（可能同时有 Physical / Override 两行，取后者优先）。</summary>
    public static (int W, int H) ParseSize(string? output)
    {
        int w = 0, h = 0;
        if (string.IsNullOrEmpty(output)) return (0, 0);
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            string value = line[(colon + 1)..].Trim();
            int x = value.IndexOf('x', StringComparison.Ordinal);
            if (x <= 0) continue;
            if (int.TryParse(value[..x].Trim(), out int pw) && int.TryParse(value[(x + 1)..].Trim(), out int ph))
            {
                w = pw; h = ph;   // 后出现的覆盖前面的：Override 优先于 Physical
            }
        }
        return (w, h);
    }

    public static (int W, int H) ScreenSize(string adb, string? serial)
    {
        var (_, output) = AndroidBridge.Run(adb, $"{SerialArg(serial)}shell wm size", 8000);
        return ParseSize(output);
    }

    /// <summary>
    /// 在整屏范围内按方向滑动。上下滑取 4/5 高度，左右滑取 4/5 宽度——
    /// 起点太靠边会触发系统返回手势，滑动就变成了退出。
    /// </summary>
    public static (bool Ok, string Message) Scroll(string adb, string? serial, string direction)
    {
        var (w, h) = ScreenSize(adb, serial);
        if (w <= 0 || h <= 0) return (false, "拿不到屏幕尺寸（wm size 失败）");

        int cx = w / 2, cy = h / 2;
        int span = Math.Max(1, (int)(h * 0.3));
        int spanX = Math.Max(1, (int)(w * 0.3));

        return direction switch
        {
            // "上滑"= 手指从下往上，内容往上走（看下面的内容）
            "up" => Swipe(adb, serial, cx, cy + span, cx, cy - span),
            "down" => Swipe(adb, serial, cx, cy - span, cx, cy + span),
            "left" => Swipe(adb, serial, cx + spanX, cy, cx - spanX, cy),
            "right" => Swipe(adb, serial, cx - spanX, cy, cx + spanX, cy),
            _ => (false, "方向只能是 up/down/left/right"),
        };
    }
}

/// <summary>
/// 系统级操作：夜间模式、启动/停止应用。这些是**真的能在运行时改外观**的少数几项，
/// 不需要重新编译——所以在"改属性要重建"的限制下，它们值得单独给出来。
/// </summary>
public static class AndroidSystem
{
    private static string SerialArg(string? serial)
        => string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";

    /// <summary>
    /// 夜间模式：`cmd uimode night yes|no`。API 29+ 才有；
    /// 老设备会报 Unknown command，这里如实转述而不是假装成功。
    /// </summary>
    public static (bool Ok, string Message) NightMode(string adb, string? serial, bool on)
    {
        string value = on ? "yes" : "no";
        var (code, output) = AndroidBridge.Run(adb, $"{SerialArg(serial)}shell cmd uimode night {value}", 10000);
        bool ok = code == 0 && !output.Contains("Unknown", StringComparison.OrdinalIgnoreCase)
                  && !output.Contains("Error", StringComparison.OrdinalIgnoreCase);
        return (ok, ok ? $"已切换到{(on ? "深色" : "浅色")}模式"
                       : "切换失败（Android 10 以下没有 cmd uimode）：\n" + output);
    }

    /// <summary>列出第三方应用包名（`pm list packages -3`）。</summary>
    public static List<string> ThirdPartyPackages(string adb, string? serial)
    {
        var (_, output) = AndroidBridge.Run(adb, $"{SerialArg(serial)}shell pm list packages -3", 15000);
        var list = new List<string>();
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("package:", StringComparison.Ordinal)) continue;
            string pkg = line["package:".Length..].Trim();
            if (pkg.Length > 0) list.Add(pkg);
        }
        return list;
    }

    /// <summary>按包名启动（用 monkey 的 LAUNCHER 意图，比 am start -n 更不依赖具体 Activity 名）。</summary>
    public static (bool Ok, string Message) Launch(string adb, string? serial, string package)
    {
        if (string.IsNullOrWhiteSpace(package)) return (false, "包名不能为空");
        var (code, output) = AndroidBridge.Run(
            adb, $"{SerialArg(serial)}shell monkey -p {package} -c android.intent.category.LAUNCHER 1", 15000);
        bool ok = code == 0 && !output.Contains("No activities found", StringComparison.OrdinalIgnoreCase);
        return (ok, ok ? $"已启动 {package}" : $"启动失败：\n{output}");
    }

    public static (bool Ok, string Message) ForceStop(string adb, string? serial, string package)
    {
        if (string.IsNullOrWhiteSpace(package)) return (false, "包名不能为空");
        var (code, output) = AndroidBridge.Run(
            adb, $"{SerialArg(serial)}shell am force-stop {package}", 10000);
        return (code == 0, code == 0 ? $"已停止 {package}" : output);
    }
}
