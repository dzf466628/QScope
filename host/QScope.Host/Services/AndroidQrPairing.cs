// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Host.Services;

/// <summary>
/// 无线调试的「二维码配对」协议实现。
///
/// 协议不是自创的，和 Android Studio 的「Pair device using Wi-Fi」完全一致
/// （AOSP packages/modules/adb/docs/dev/adb_wifi.md）：
///
///   二维码内容 = WIFI:T:ADB;S:&lt;服务实例名&gt;;P:&lt;6 位配对码&gt;;
///
/// 三段都容易被字面误会：
///   · 前缀 "WIFI:" 只是借 WPA3 的二维码格式，**跟 Wi-Fi 无关**，不读 SSID、不要定位权限；
///   · S 不是 SSID，是让手机以这个名字广播 `_adb-tls-pairing._tcp`；
///   · P 不是 Wi-Fi 密码，是这次配对的 6 位码。
///
/// 为什么服务名带随机后缀：手机扫码后会以这个实例名广播配对服务，
/// 电脑靠它认领"是我这张码被扫了"——同名就会跟同一网络里别人的码串台。
///
/// 本类只做协议与时序，不含任何界面：二维码画在连接窗口里（用户要求别单开窗口）。
/// </summary>
public static class AndroidQrPairing
{
    /// <summary>等手机扫码的上限。要开相机、对焦，60 秒经常不够。</summary>
    public const int ScanTimeoutSeconds = 120;

    /// <summary>配对成功后等连接端口的上限（手机要重启发 adbd 的 TLS 服务）。</summary>
    public const int ConnectTimeoutSeconds = 20;

    /// <summary>服务实例名。前缀用 studio- 与 Android Studio 保持一致（AOSP 文档里 QR 配对的约定）。</summary>
    public static string NewService() => "studio-qscope-" + RandomSuffix(6);

    public static string NewCode() => Random.Shared.Next(100000, 1000000).ToString();

    public static string Payload(string service, string code) => $"WIFI:T:ADB;S:{service};P:{code};;";

    /// <summary>
    /// 跑完整流程：等配对广播 → adb pair → 等连接端口 → adb connect。
    /// report 每步都会调用一次，窗口直接拿它当状态行；ct 用来在关窗时停掉。
    /// </summary>
    public static (bool Ok, string Message) Run(
        string adb, string service, string code, Action<string> report, CancellationToken ct)
    {
        // ---- 1. 等手机扫码后广播配对服务 ----
        var deadline = DateTime.UtcNow.AddSeconds(ScanTimeoutSeconds);
        string? pairAddress = null;
        while (DateTime.UtcNow < deadline)
        {
            if (ct.IsCancellationRequested) return (false, "已取消。");

            var (ok, services, error) = TryDiscover(adb);
            if (!ok) return (false, "扫描局域网失败：" + error);

            var hit = services.FirstOrDefault(s =>
                s.IsPairing && s.Name.Contains(service, StringComparison.OrdinalIgnoreCase));
            if (hit != null) { pairAddress = hit.Address; break; }

            Thread.Sleep(1000);
        }
        if (pairAddress == null)
        {
            return (false,
                $"等了 {ScanTimeoutSeconds} 秒都没看到手机广播配对服务。检查：\n"
                + "① 手机扫的确实是这张码；② 手机和电脑在同一 Wi-Fi；\n"
                + "③ 路由器没开「AP 隔离」（访客网络常见，会挡掉 mDNS 组播）。");
        }

        // ---- 2. 配对 ----
        report($"发现手机：{pairAddress}，正在配对…");
        var pair = AndroidBridge.Pair(adb, pairAddress, code);
        if (!pair.Ok) return (false, pair.Message);

        // ---- 3. 等连接端口并建立会话 ----
        report("配对成功，正在建立调试连接…");
        string ip = pairAddress.Split(':')[0];
        var connDeadline = DateTime.UtcNow.AddSeconds(ConnectTimeoutSeconds);
        string? connectAddress = null;

        while (DateTime.UtcNow < connDeadline)
        {
            if (ct.IsCancellationRequested) return (true, "已配对（窗口已关闭，未等待连接完成）。");

            // adb 自己在 mDNS 发现后也会自动连，先把这种情况认下来
            if (AndroidBridge.ListDevices(adb).Any(d => d.IsOnline && d.Serial.StartsWith(ip + ":", StringComparison.Ordinal)))
                return (true, $"已配对并连接成功：{ip}（adb 自动连接）");

            var (ok, services, _) = TryDiscover(adb);
            if (ok)
            {
                var hit = services.FirstOrDefault(s =>
                    s.IsConnect && s.Address.StartsWith(ip + ":", StringComparison.Ordinal));
                if (hit != null) { connectAddress = hit.Address; break; }
            }
            Thread.Sleep(1000);
        }

        if (connectAddress == null)
        {
            // 配对已完成，这一步失败不该说成"配对失败"——否则用户会去重扫一遍
            return (true,
                "配对成功，但没等到连接端口。回到手机「无线调试」页面看顶部「IP 地址和端口」，\n"
                + "把端口填进「连接端口」再点「连接」即可。");
        }

        var conn = AndroidBridge.Connect(adb, connectAddress);
        return conn.Ok
            ? (true, $"配对并连接成功：{connectAddress}")
            : (true, $"配对成功，但连接失败：{conn.Message}");
    }

    /// <summary>
    /// 扫一次 mDNS。把「扫不到」和「adb 本身出错」分开：
    /// 前者是网络问题（让用户检查 Wi-Fi / AP 隔离），后者是环境问题（adb 路径、daemon），
    /// 混成一句"没发现设备"会让人一直往网络方向查。
    /// </summary>
    private static (bool Ok, IReadOnlyList<AndroidMdnsService> Services, string Error) TryDiscover(string adb)
    {
        try
        {
            return (true, AndroidBridge.DiscoverMdns(adb), "");
        }
        catch (Exception e)
        {
            return (false, Array.Empty<AndroidMdnsService>(), e.Message);
        }
    }

    /// <summary>随机后缀：只用小写字母数字，二维码里不需要转义。</summary>
    private static string RandomSuffix(int length)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        var sb = new System.Text.StringBuilder(length);
        for (int i = 0; i < length; i++) sb.Append(alphabet[Random.Shared.Next(alphabet.Length)]);
        return sb.ToString();
    }
}
