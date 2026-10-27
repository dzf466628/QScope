// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace QScope.Host.Services;

/// <summary>
/// 轻量使用统计（htsj）。就俩原因：看看有没有人用，顺便看看哪个功能该砍。
///
/// 三条硬规矩（任何一条破了都不如不做）：
/// 1. 绝不阻塞主线程——start/heartbeat 在后台线程上报；exit 走同步但全程静默；
/// 2. 失败一律静默——网络错误、超时、证书问题、JSON 解析失败，不弹窗不抛异常不写日志刷屏；
/// 3. 严格脱敏——机器标识是 MAC+卷序列号的 SHA256 前 16 位（不可逆），
///    计算机名只留前 5 位，IP 只留前三段。完整原文不出进程。
///
/// 分寸：不上报任何用户文件、路径、素材内容、控件文本——feat 里只有功能名和次数。
/// 用户可用环境变量 HTSJ_DISABLE=1 完全关闭（连 start 都不发送）。
/// </summary>
internal static class Telemetry
{
    private const string Endpoint = "https://dudua.synology.me:8443/htsj/api/app/report";
    private const string App = "qscope";
    /// <summary>
    /// 心跳间隔。调试类工具用户会长时间开着，60 秒一次等于一小时 60 次请求：
    /// 对一个只看"有没有人在用"的统计来说纯属浪费，也容易让人觉得被盯着。
    /// 15 分钟足够判断会话是否还活着。
    /// </summary>
    private const int HeartbeatMs = 15 * 60 * 1000;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly ConcurrentDictionary<string, int> Feat = new();

    private static string? _instanceId;
    private static string? _machineHash;
    private static string? _hostMask;
    private static string? _osField;
    private static string? _ipMask;
    private static DateTime _startedAt;
    private static System.Timers.Timer? _hbTimer;
    private static bool _disabled;

    /// <summary>
    /// 测试注入口：真实 HTTP 发送前由测试替换掉发送动作（不联网也能验证 payload）。
    /// 用自动属性而不是字段——字段在这里永远是 null（本程序集内无人赋值），
    /// 编译器会报 CS0649，而这条警告本身没有诊断价值。
    /// </summary>
    internal static Func<string, string, Task>? SendOverride { get; set; }

    public static void Track(string feature) => Feat.AddOrUpdate(feature, 1, (_, v) => v + 1);

    public static void Start()
    {
        try
        {
            _disabled = Environment.GetEnvironmentVariable("HTSJ_DISABLE") == "1";
            if (_disabled) return;
            _startedAt = DateTime.Now;
            CollectIdentity();
            _hbTimer = new System.Timers.Timer(HeartbeatMs) { AutoReset = true };
            _hbTimer.Elapsed += (_, _) => Report("hb");
            _hbTimer.Start();
            Report("start");
        }
        catch { /* 任何初始化问题都不影响软件运行 */ }
    }

    public static void Exit()
    {
        try
        {
            if (_hbTimer == null) return;   // 未启动（被禁用/异常）就没有对应会话，不上报
            _hbTimer.Stop();
            var up = (long)(DateTime.Now - _startedAt).TotalSeconds;
            var feat = Feat.ToDictionary(kv => kv.Key, kv => kv.Value);
            // exit 是最后一次机会：同步发（最多等 5 秒超时），失败即失
            Report("exit", new { up, feat }, wait: true);
        }
        catch { /* 遥测是附加能力：发不出去就丢掉，绝不打扰用户 */ }
    }

    // ==================== 上报 ====================

    private static void Report(string eventType, object? extra = null, bool wait = false)
    {
        var payload = BuildPayload(eventType, extra);
        var task = SendAsync(Endpoint, payload);
        if (wait) { try { task.Wait(SendTimeoutMs); } catch { /* 退出前最多等一次，超时就放弃 */ } }
        else task.ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnFaulted);   // 显式吞掉未观察异常
    }

    internal static int SendTimeoutMs = 5000;

    internal static async Task SendAsync(string url, string json)
    {
        // 测试注入优先：有替身就完全不走网络
        if (SendOverride is { } stub)
        {
            await stub(url, json).ConfigureAwait(false);
            return;
        }
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync(url, content).ConfigureAwait(false);
        _ = resp.StatusCode;   // 响应内容不关心；非 2xx 也算"到达"，服务端自己记
    }

    private static string BuildPayload(string eventType, object? extra)
    {
        var dict = new Dictionary<string, object?>
        {
            ["app"] = App,
            ["t"] = eventType,
            ["v"] = VersionText(),
            ["id"] = _instanceId ?? "",
            ["h"] = _machineHash ?? "",
            ["hm"] = _hostMask ?? "",
            ["os"] = _osField ?? "",
            ["ip"] = _ipMask ?? "",
        };
        if (extra != null)
        {
            // 附加字段整体并入顶层（up / feat），feat 保持为对象
            var node = System.Text.Json.Nodes.JsonNode.Parse(
                System.Text.Json.JsonSerializer.Serialize(extra)) as System.Text.Json.Nodes.JsonObject;
            if (node != null)
                foreach (var kv in node)
                    dict[kv.Key] = kv.Value?.DeepClone();
        }
        return System.Text.Json.JsonSerializer.Serialize(dict);
    }

    private static string VersionText()
    {
        try
        {
            var v = typeof(Telemetry).Assembly.GetName().Version;
            return v == null ? "0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch { return "0.0"; }
    }

    // ==================== 身份采集 ====================

    private static void CollectIdentity()
    {
        _instanceId = LoadOrCreateInstanceId();

        // 机器标识：MAC + 卷序列号拼接后 SHA256，取前 16 位 hex（不可逆）
        string raw = MacHex();
        if (OperatingSystem.IsWindows())
        {
            try { raw += GetWindowsVolumeSerial("C:\\").ToString("X8"); }
            catch { /* 拿不到卷序列号就只用 MAC */ }
        }
        _machineHash = HashMachine(raw);

        _hostMask = MaskHost(Environment.MachineName);
        _osField = BuildOsField();
        _ipMask = DetectIpMask() ?? "";
    }

    internal static string MacHex()
    {
        var mac = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetPhysicalAddress().GetAddressBytes())
            .FirstOrDefault(b => b.Length > 0);
        return mac != null ? Convert.ToHexString(mac) : "";
    }

    /// <summary>机器哈希（纯函数可测）：输入 → SHA256 前 16 位 hex，不可逆。</summary>
    internal static string HashMachine(string raw)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
    }

    /// <summary>计算机名脱敏：保留前 5 位，其余一律换成 *（DESKTOP-ABC → DESKT***）。</summary>
    internal static string MaskHost(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return "***";
        return name.Length <= 5 ? name + "***" : name[..5] + "***";
    }

    /// <summary>IP 脱敏：只保留前三段（192.168.1.*），完整 IP 不出进程。</summary>
    internal static string? MaskIp(string ipv4)
    {
        var parts = ipv4.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}.*" : null;
    }

    private static string? DetectIpMask()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()
                         .Where(n => n.OperationalStatus == OperationalStatus.Up
                                     && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                    if (addr.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        return MaskIp(addr.Address.ToString());
        }
        catch { /* 取不到网卡地址就当作没有：这一项只用于城市级粗判，缺了不影响统计 */ }
        return null;
    }

    internal static string BuildOsFieldForTest() => BuildOsField();

    private static string BuildOsField()
    {
        var v = Environment.OSVersion.Version;
        var name = OperatingSystem.IsWindows() ? "Windows"
                 : OperatingSystem.IsMacOS() ? "macOS"
                 : "Linux";
        return $"{name}-{v.Major}-{v.Major}.{v.Minor}.{v.Build}";
    }

    private static string LoadOrCreateInstanceId()
    {
        try
        {
            var file = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope", "instance.id");
            if (File.Exists(file))
            {
                var existing = File.ReadAllText(file).Trim();
                if (existing.Length >= 8) return existing;
            }
            var id = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, id);
            return id;
        }
        catch { return Guid.NewGuid().ToString("N"); }   // 写不进就本次运行用临时的
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(string rootPath,
        StringBuilder? volumeName, uint volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength,
        out uint fileSystemFlags, StringBuilder? fileSystemName, uint fileSystemNameSize);

    private static uint GetWindowsVolumeSerial(string root)
    {
        if (!GetVolumeInformation(root, null, 0, out uint serial, out _, out _, null, 0))
            throw new InvalidOperationException("GetVolumeInformation failed");
        return serial;
    }
}
