// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Text;

namespace QScope.Host.Services;

/// <summary>一部安卓设备（USB 或无线）。</summary>
public sealed class AndroidDevice
{
    /// <summary>adb 的设备标识；无线设备形如 `192.168.0.5:41234`。</summary>
    public string Serial { get; init; } = "";
    /// <summary>`device` / `offline` / `unauthorized` / `no permissions` 等原样保留。</summary>
    public string State { get; init; } = "";
    public string Model { get; init; } = "";
    public string Product { get; init; } = "";

    public bool IsWireless => Serial.Contains(':');
    public bool IsOnline => State == "device";
    /// <summary>手机端还没点「允许 USB 调试」——这是最常见的"连上了但用不了"。</summary>
    public bool IsUnauthorized => State == "unauthorized";

    /// <summary>列表里显示的一行字：型号优先，拿不到就退回 serial。</summary>
    public string Label
    {
        get
        {
            string name = !string.IsNullOrEmpty(Model) ? Model
                        : !string.IsNullOrEmpty(Product) ? Product
                        : Serial;
            string where = IsWireless ? "无线" : "USB";
            string suffix = IsOnline ? "" : $"（{State}）";
            return $"{name} · {where} · {Serial}{suffix}";
        }
    }
}

/// <summary>`adb mdns services` 发现的一条服务。</summary>
public sealed class AndroidMdnsService
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string Address { get; init; } = "";

    /// <summary>`_adb-tls-pairing._tcp`：只在手机打开"使用配对码配对"时广播。</summary>
    public bool IsPairing => Type.Contains("pairing", StringComparison.OrdinalIgnoreCase);
    /// <summary>`_adb-tls-connect._tcp`：配对成功后一直广播，能直接 connect。</summary>
    public bool IsConnect => Type.Contains("connect", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 安卓设备连接层：定位 adb、列设备、mDNS 发现、配对、连接。
///
/// 全部走 adb 官方命令行，不自己实现配对协议——adb 的配对是 TLS-PSK + SPAKE2，
/// 自己实现等于跟着 Android 版本重新逆向一遍，收益为零。
///
/// 为什么先做这套而不是控件树：安卓模式的第一道门槛是"有没有可用的运行目标"。
/// 这一步打通了，后面的树/属性/回写才有地方落。
/// </summary>
public static class AndroidBridge
{
    /// <summary>
    /// 定位 adb.exe。顺序：显式指定 → ANDROID_HOME / ANDROID_SDK_ROOT →
    /// 常见安装目录 → PATH。
    ///
    /// 不写死路径：用户可能用 Android Studio 自带的 SDK，也可能是独立装的
    /// platform-tools，还有人只把它加进了 PATH。
    /// </summary>
    public static string? LocateAdb(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return explicitPath;

        var candidates = new List<string>();
        foreach (string env in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
        {
            string? sdk = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrWhiteSpace(sdk))
                candidates.Add(Path.Combine(sdk, "platform-tools", "adb.exe"));
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
            candidates.Add(Path.Combine(local, "Android", "Sdk", "platform-tools", "adb.exe"));
        candidates.Add(@"C:\Android\Sdk\platform-tools\adb.exe");
        candidates.Add(@"C:\Android\platform-tools\adb.exe");

        foreach (string path in candidates)
        {
            try { if (File.Exists(path)) return path; } catch { /* 路径非法就跳过 */ }
        }

        // 最后才看 PATH：where.exe 的返回可能就是我们要的东西
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = "adb.exe",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (string raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string path = raw.Trim();
                    if (path.Length > 0 && File.Exists(path)) return path;
                }
            }
        }
        catch { /* 没有 where.exe 或没装 adb 都走这里 */ }

        return null;
    }

    /// <summary>解析 `adb devices -l`。纯函数，可喂字符串测。</summary>
    public static List<AndroidDevice> ParseDevices(string output)
    {
        var list = new List<AndroidDevice>();
        if (string.IsNullOrEmpty(output)) return list;

        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;
            // 跳过表头与守护进程启停提示（`* daemon not running...`）
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("*")) continue;

            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string model = "", product = "";
            for (int i = 2; i < parts.Length; i++)
            {
                int colon = parts[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = parts[i][..colon];
                string value = parts[i][(colon + 1)..];
                if (key == "model") model = value.Replace('_', ' ');
                else if (key == "product") product = value;
            }
            list.Add(new AndroidDevice
            {
                Serial = parts[0],
                State = parts[1],
                Model = model,
                Product = product,
            });
        }
        return list;
    }

    /// <summary>解析 `adb mdns services`。纯函数，可喂字符串测。</summary>
    public static List<AndroidMdnsService> ParseMdns(string output)
    {
        var list = new List<AndroidMdnsService>();
        if (string.IsNullOrEmpty(output)) return list;

        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("List of discovered", StringComparison.OrdinalIgnoreCase)) continue;
            // adb 首次启动会在同一路输出里打印 "* daemon not running; starting now at tcp:5037"，
            // 不排掉的话会被当成一条服务（地址变成 "not"），列表里凭空多出一台假设备。
            if (line.StartsWith("*")) continue;

            // 正常是三列，用制表符分隔；有些版本会用空格补齐，两种都认
            string[] parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
                parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;

            // 第三列必须是 host:port；不符合说明这行不是服务记录
            string address = parts[2].Trim();
            if (!address.Contains(':')) continue;

            list.Add(new AndroidMdnsService
            {
                Name = parts[0].Trim(),
                Type = parts[1].Trim(),
                Address = address,
            });
        }
        return list;
    }

    /// <summary>跑一条外部命令，合并 stdout/stderr。超时返回 -1，不抛。</summary>
    public static (int Code, string Output) Run(string adbPath, string args, int timeoutMs = 15000,
                                                string? workingDir = null,
                                                IReadOnlyDictionary<string, string>? env = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adbPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            // .bat/.cmd 不能直接 CreateProcess：会报"不是有效的 Win32 应用程序"。
            // gradlew 就是 .bat，所以这里必须套一层 cmd.exe。
            if (adbPath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
                || adbPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                psi.FileName = "cmd.exe";
                psi.Arguments = $"/c \"\"{adbPath}\" {args}\"";
            }
            // gradlew 这类脚本必须在工程目录里跑，否则 Gradle 找不到 settings.gradle
            if (!string.IsNullOrEmpty(workingDir)) psi.WorkingDirectory = workingDir;
            // 子进程需要额外环境变量时（比如 gradlew 要 JAVA_HOME）在这里注入，
            // 不去改当前进程的全局环境——那会影响用户其它正在跑的任务。
            if (env != null)
                foreach (var (key, value) in env) psi.Environment[key] = value;
            using Process? p = Process.Start(psi);
            if (p == null) return (-1, "无法启动 adb 进程");

            // 先并行读两个流再等退出：反序可能在管道写满时互等
            Task<string> outTask = p.StandardOutput.ReadToEndAsync();
            Task<string> errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { /* 已经退出 */ }
                return (-1, $"adb {args} 超时（{timeoutMs} ms）");
            }
            string text = (outTask.Result + "\n" + errTask.Result).Trim();
            return (p.ExitCode, text);
        }
        catch (Exception e)
        {
            return (-1, e.Message);
        }
    }

    /// <summary>确保 adb 服务已启动（首次调用会把守护进程拉起来，可能要等一两秒）。</summary>
    public static void EnsureServer(string adbPath) => Run(adbPath, "start-server", 20000);

    /// <summary>列出设备（含无线已连接设备）。</summary>
    public static List<AndroidDevice> ListDevices(string adbPath)
        => ParseDevices(Run(adbPath, "devices -l").Output);

    /// <summary>mDNS 发现局域网里开着无线调试的设备。</summary>
    public static List<AndroidMdnsService> DiscoverMdns(string adbPath)
        => ParseMdns(Run(adbPath, "mdns services", 20000).Output);

    /// <summary>
    /// 配对：`adb pair <ip>:<配对端口> <6 位码>`。
    /// 注意配对端口与连接端口不是同一个——手机上「无线调试」页面显示的
    /// `IP 地址和端口` 是**连接端口**，点进「使用配对码配对」后弹窗里那个才是**配对端口**。
    /// 这一条最容易搞错，所以错误提示里要写清楚。
    /// </summary>
    public static (bool Ok, string Message) Pair(string adbPath, string hostPort, string code)
    {
        hostPort = (hostPort ?? "").Trim();
        code = (code ?? "").Trim();
        if (hostPort.Length == 0 || code.Length == 0)
            return (false, "IP:配对端口 和 配对码都不能为空");

        var (rc, output) = Run(adbPath, $"pair {hostPort} {code}", 30000);
        if (output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
            return (true, output);
        if (output.Contains("Wrong password", StringComparison.OrdinalIgnoreCase)
            || output.Contains("failed to authenticate", StringComparison.OrdinalIgnoreCase))
            return (false, "配对码不对，或者配对弹窗已经超时关闭了。请在手机上重新点「使用配对码配对设备」再试。");
        if (output.Contains("failed to connect", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Connection refused", StringComparison.OrdinalIgnoreCase))
            return (false, $"连不上 {hostPort}。确认手机和电脑在同一个 Wi-Fi，且填的是**配对端口**"
                         + "（不是页面上那个连接端口），弹窗要一直开着。\n" + output);
        return (rc == 0, output);
    }

    /// <summary>连接：`adb connect <ip>:<连接端口>`。配对成功后用它建立会话。</summary>
    public static (bool Ok, string Message) Connect(string adbPath, string hostPort)
    {
        hostPort = (hostPort ?? "").Trim();
        if (hostPort.Length == 0) return (false, "IP:端口 不能为空");

        var (rc, output) = Run(adbPath, $"connect {hostPort}", 20000);
        string lowered = output.ToLowerInvariant();
        if (lowered.Contains("connected to")) return (true, output);
        if (lowered.Contains("cannot connect") || lowered.Contains("failed to connect"))
            return (false, $"连不上 {hostPort}。按可能性排查：\n"
                         + "① 这台电脑还没和手机配对过——点「二维码配对…」，或用上面的配对码配对；\n"
                         + "② 端口不是当前「无线调试」页面上的那个（关掉重开无线调试会换端口）；\n"
                         + "③ 手机锁屏 / 切换了 Wi-Fi / 路由器隔离了设备。\n" + output);
        return (rc == 0, output);
    }

    public static (bool Ok, string Message) Disconnect(string adbPath, string hostPort)
    {
        hostPort = (hostPort ?? "").Trim();
        if (hostPort.Length == 0) return (false, "IP:端口 不能为空");
        var (rc, output) = Run(adbPath, $"disconnect {hostPort}", 10000);
        return (rc == 0, output);
    }

    /// <summary>把 "192.168.0.5" + "41234" 拼成 adb 要的 host:port，容忍用户把冒号一起粘进来。</summary>
    public static string ComposeHostPort(string host, string port)
    {
        host = (host ?? "").Trim();
        port = (port ?? "").Trim();
        if (port.Length == 0 && host.Contains(':')) return host;   // 整串粘进 IP 框也能用
        return port.Length == 0 ? host : $"{host}:{port}";
    }
}
