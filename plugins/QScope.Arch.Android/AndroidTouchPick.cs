// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace QScope.Arch.Android;

/// <summary>
/// 真机点击拾取：在手机上点哪儿，树就跳到对应控件。
///
/// 实现方式：`adb shell getevent -lt /dev/input/eventN` 监听触摸屏的原始事件。
/// 为什么不用"轮询 dump 比对界面变化"：点一下改的是状态（勾选、进度），
/// 界面结构可能一模一样，靠 diff 根本认不出"他点的是哪个"。
///
/// 坐标要换算：getevent 报的是触摸屏的 raw 值，量程不一定等于屏幕像素
/// （有的机器报 0..1079，有的报 0..32767），所以先用 `getevent -pl` 读 ABS 量程，
/// 再按 屏幕宽 / (max+1) 缩放。少这一步的话，iPad 尺寸的屏点右上角会选中最左下角。
///
/// 只处理"手指抬起"那一刻：按下时坐标还在滑动中被不断覆盖，
/// 抬起时的位置才是用户心里的"我点的是这里"。
/// </summary>
public sealed class AndroidTouchPick : IDisposable
{
    private Process? _process;
    private Thread? _reader;
    private volatile bool _stopping;

    /// <summary>手指抬起时触发，参数是**屏幕像素坐标**（已按量程换算）。</summary>
    public event Action<int, int>? Tapped;

    /// <summary>监听意外中断（设备掉线、getevent 被杀）。</summary>
    public event Action<string>? Stopped;

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>找触摸屏设备 + 量程。返回的 device 形如 /dev/input/event3。</summary>
    public static (string? Device, int MaxX, int MaxY, string Message) ProbeTouchDevice(string adb, string serial)
    {
        var probe = AndroidBridge.Run(adb, $"-s {serial} shell getevent -pl", 15000);
        if (probe.Code != 0 && probe.Output.Length == 0)
            return (null, 0, 0, "读不到输入设备：" + probe.Output);
        return ParseTouchDevice(probe.Output);
    }

    /// <summary>
    /// 解析 `getevent -pl` 的输出。抽成纯函数是为了能离线钉住：
    /// 真机上这行是 `ABS_MT_POSITION_X  : value 0, min 0, max 1079, ...`，
    /// 但不同内核对空格与字段顺序有出入，正则错一位就整块功能失效。
    /// </summary>
    public static (string? Device, int MaxX, int MaxY, string Message) ParseTouchDevice(string output)
    {
        string? current = null;
        string? best = null;
        int maxX = 0, maxY = 0;
        int bestX = 0, bestY = 0;

        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            var dev = Regex.Match(line, @"^add device \d+:\s*(/dev/input/event\d+)");
            if (dev.Success)
            {
                // 换设备：把上一个块的量程结算掉（取第一个 X/Y 都全的设备）
                if (current != null && maxX > 0 && maxY > 0 && best == null)
                {
                    best = current; bestX = maxX; bestY = maxY;
                }
                current = dev.Groups[1].Value;
                maxX = maxY = 0;
                continue;
            }
            if (current == null) continue;
            if (line.Contains("ABS_MT_POSITION_X"))
            {
                var m = Regex.Match(line, @"max\s+(\d+)");
                if (m.Success) maxX = int.Parse(m.Groups[1].Value);
            }
            else if (line.Contains("ABS_MT_POSITION_Y"))
            {
                var m = Regex.Match(line, @"max\s+(\d+)");
                if (m.Success) maxY = int.Parse(m.Groups[1].Value);
            }
        }
        if (best == null && current != null && maxX > 0 && maxY > 0)
        {
            best = current; bestX = maxX; bestY = maxY;
        }
        if (best == null)
            return (null, 0, 0, "这台设备没报告多点触控坐标轴（ABS_MT_POSITION_X/Y），无法做点击拾取。");
        return (best, bestX, bestY, $"触摸设备 {best}，量程 {bestX}×{bestY}");
    }

    /// <summary>一行 getevent 里是否带坐标；带就返回解析出的 raw 值。</summary>
    public static (bool IsX, int Value) ParseAxis(string line)
    {
        var mx = Regex.Match(line, @"ABS_MT_POSITION_X\s+([0-9a-fA-F]+)");
        if (mx.Success) return (true, Convert.ToInt32(mx.Groups[1].Value, 16));
        return (false, 0);
    }

    public static (bool IsY, int Value) ParseAxisY(string line)
    {
        var my = Regex.Match(line, @"ABS_MT_POSITION_Y\s+([0-9a-fA-F]+)");
        if (my.Success) return (true, Convert.ToInt32(my.Groups[1].Value, 16));
        return (false, 0);
    }

    /// <summary>手指抬起：TRACKING_ID 变 -1，或 BTN_TOUCH 的 UP。</summary>
    public static bool IsFingerUp(string line)
        => Regex.IsMatch(line, @"ABS_MT_TRACKING_ID\s+ffffffff")
           || Regex.IsMatch(line, @"BTN_TOUCH\s+UP");

    /// <summary>
    /// 开始监听。screenW/H 是**屏幕像素**（一般取截图尺寸），用于把 raw 坐标换算过去。
    /// </summary>
    public (bool Ok, string Message) Start(string adb, string serial, int screenW, int screenH)
    {
        Stop();
        var (device, maxX, maxY, message) = ProbeTouchDevice(adb, serial);
        if (device == null) return (false, message);
        if (screenW <= 0 || screenH <= 0) return (false, "拿不到屏幕尺寸（截图还没出来？）");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adb,
                Arguments = $"-s {serial} shell getevent -lt {device}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            _process = Process.Start(psi);
            if (_process == null) return (false, "无法启动 getevent");

            // stderr 只重定向不读的话，getevent 报错时写满管道会把进程卡死、事件流跟着断。
            // 这里起个后台任务持续丢弃：getevent 的错误信息对用户没有可操作性，不值得展示。
            var errSource = _process.StandardError;
            _ = Task.Run(() =>
            {
                try { while (errSource.ReadLine() != null) { } }
                catch { /* 进程被 Stop() kill 时流会断 */ }
            });
        }
        catch (Exception e)
        {
            return (false, "启动 getevent 失败：" + e.Message);
        }

        double scaleX = (double)screenW / (maxX + 1);
        double scaleY = (double)screenH / (maxY + 1);
        _stopping = false;
        var proc = _process;

        _reader = new Thread(() =>
        {
            int x = -1, y = -1;
            try
            {
                string? line;
                while ((line = proc.StandardOutput.ReadLine()) != null)
                {
                    if (_stopping) break;

                    // 坐标与抬起都用抽出来的纯函数解析（HostSmoke 里用真机抓到的样例行钉过）
                    var ax = ParseAxis(line);
                    if (ax.IsX) { x = ax.Value; continue; }
                    var ay = ParseAxisY(line);
                    if (ay.IsY) { y = ay.Value; continue; }
                    if (!IsFingerUp(line) || x < 0 || y < 0) continue;

                    int sx = (int)Math.Round(x * scaleX);
                    int sy = (int)Math.Round(y * scaleY);
                    sx = Math.Clamp(sx, 0, screenW - 1);
                    sy = Math.Clamp(sy, 0, screenH - 1);
                    x = y = -1;                       // 一次点击只报一次
                    Tapped?.Invoke(sx, sy);
                }
            }
            catch { /* 进程被强杀时会抛，属于正常停止路径 */ }

            if (_stopping) return;
            string why = "监听已停止（设备可能断开或屏幕锁定）。";
            try
            {
                string err = proc.StandardError.ReadToEnd();
                if (!string.IsNullOrWhiteSpace(err)) why += "\n" + err.Trim();
            }
            catch { }
            Stopped?.Invoke(why);
        })
        { IsBackground = true, Name = "android-touch-pick" };
        _reader.Start();
        return (true, message + $"，按 {screenW}×{screenH} 换算");
    }

    public void Stop()
    {
        _stopping = true;
        try { _process?.Kill(true); } catch { /* 已经退出 */ }
        try { _process?.Dispose(); } catch { }
        _process = null;
    }

    public void Dispose() => Stop();
}
