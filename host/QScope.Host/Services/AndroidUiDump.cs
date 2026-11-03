// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace QScope.Host.Services;

/// <summary>uiautomator 抓到的一个节点。</summary>
public sealed class AndroidUiNode
{
    public string Cls { get; init; } = "";
    public string Text { get; init; } = "";
    public string ResourceId { get; init; } = "";
    public string ContentDesc { get; init; } = "";
    public string Package { get; init; } = "";

    public int Left { get; init; }
    public int Top { get; init; }
    public int Right { get; init; }
    public int Bottom { get; init; }
    public string BoundsRaw { get; init; } = "";

    public bool Clickable { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Checked { get; init; }
    public bool Scrollable { get; init; }
    public bool Selected { get; init; }
    public bool Password { get; init; }

    public List<AndroidUiNode> Children { get; } = new();

    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);

    /// <summary>类名去掉 `android.widget.` 前缀，列表里只留最后一段。</summary>
    public string ShortClass
    {
        get
        {
            if (string.IsNullOrEmpty(Cls)) return "?";
            int dot = Cls.LastIndexOf('.');
            return dot >= 0 && dot < Cls.Length - 1 ? Cls[(dot + 1)..] : Cls;
        }
    }

    /// <summary>resource-id 去掉 `包名:id/` 前缀。</summary>
    public string ShortId
    {
        get
        {
            if (string.IsNullOrEmpty(ResourceId)) return "";
            int slash = ResourceId.IndexOf("/id/", StringComparison.Ordinal);
            if (slash >= 0) return ResourceId[(slash + 4)..];
            int colon = ResourceId.LastIndexOf('/');
            return colon >= 0 && colon < ResourceId.Length - 1 ? ResourceId[(colon + 1)..] : ResourceId;
        }
    }

    /// <summary>树里显示的一行：类名 + 关键标识，尽量一眼认出是谁。</summary>
    public string Label
    {
        get
        {
            var parts = new List<string> { ShortClass };
            if (ShortId.Length > 0) parts.Add("#" + ShortId);
            if (!string.IsNullOrEmpty(Text))
                parts.Add("“" + (Text.Length > 24 ? Text[..24] + "…" : Text) + "”");
            else if (!string.IsNullOrEmpty(ContentDesc))
                parts.Add("[" + ContentDesc + "]");
            parts.Add($"{Width}×{Height}");
            if (!Enabled) parts.Add("禁用");
            if (Clickable) parts.Add("可点");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>深度优先遍历（含自己）。</summary>
    public IEnumerable<AndroidUiNode> Walk()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var d in child.Walk())
                yield return d;
    }

    /// <summary>
    /// 浅拷贝：复制自身属性但**不带子节点**。
    /// 搜索过滤要重建一棵剪枝后的树，直接改原树会把缓存的那份也剪掉——
    /// 用户清空关键字后就再也回不来了。
    /// </summary>
    public AndroidUiNode CloneShallow() => new()
    {
        Cls = Cls,
        Text = Text,
        ResourceId = ResourceId,
        ContentDesc = ContentDesc,
        Package = Package,
        Left = Left,
        Top = Top,
        Right = Right,
        Bottom = Bottom,
        BoundsRaw = BoundsRaw,
        Clickable = Clickable,
        Enabled = Enabled,
        Checked = Checked,
        Scrollable = Scrollable,
        Selected = Selected,
        Password = Password,
    };
}

/// <summary>
/// 通过 uiautomator 抓当前屏幕的控件树——**只读**，且不需要给被测 App 加任何东西。
///
/// 为什么从这条路开始：它是唯一"零侵入"的树来源。Layout Inspector 那条要
/// JDWP + 应用内 agent（或 androidx.inspection），在拿到真机验证之前不值得先铺那么重。
/// 代价是它给的是**无障碍树**：只有 text / resource-id / class / bounds 这些
/// 语义信息，没有字号、颜色、padding 这些样式属性。所以这一版定位是
/// "先能看见结构"，样式与实时改留给第二阶段。
/// </summary>
public static class AndroidUiDump
{
    private const string RemotePath = "/sdcard/qscope_dump.xml";

    private static string SerialArg(string? serial)
        => string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";

    /// <summary>抓一次层级 XML。失败返回 (null, 原因)。</summary>
    public static (string? Xml, string Message) Dump(string adbPath, string? serial, int timeoutMs = 20000)
    {
        var (dumpCode, dumpOut) = AndroidBridge.Run(
            adbPath, $"{SerialArg(serial)}shell uiautomator dump {RemotePath}", timeoutMs);
        if (dumpCode != 0 || !dumpOut.Contains("dumped to", StringComparison.OrdinalIgnoreCase))
            return (null, "抓取失败：" + dumpOut);

        var (catCode, xml) = AndroidBridge.Run(
            adbPath, $"{SerialArg(serial)}exec-out cat {RemotePath}", timeoutMs);
        if (catCode != 0 || !xml.Contains("<hierarchy", StringComparison.Ordinal))
            return (null, "读取失败：" + xml);
        return (xml, "ok");
    }

    /// <summary>
    /// 解析层级 XML。纯函数，可喂字符串测。
    ///
    /// 注意 uiautomator 的 XML 只有一个 `<hierarchy>` 根，真正的窗口是它下面的若干 `<node>`；
    /// 弹窗（对话框/输入法）会作为**同级**的另一个顶层 node 出现，所以这里返回列表而不是单根。
    /// </summary>
    public static List<AndroidUiNode> Parse(string? xml)
    {
        var roots = new List<AndroidUiNode>();
        if (string.IsNullOrWhiteSpace(xml)) return roots;

        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return roots; }   // 抓取被截断时会给半截 XML，宁可空也别抛

        var top = doc.Root;
        if (top == null) return roots;
        if (top.Name.LocalName != "hierarchy") return roots;

        foreach (var el in top.Elements("node"))
            roots.Add(Convert(el));
        return roots;
    }

    private static AndroidUiNode Convert(XElement el)
    {
        var (l, t, r, b) = ParseBounds((string?)el.Attribute("bounds") ?? "");
        var node = new AndroidUiNode
        {
            Cls = (string?)el.Attribute("class") ?? "",
            Text = (string?)el.Attribute("text") ?? "",
            ResourceId = (string?)el.Attribute("resource-id") ?? "",
            ContentDesc = (string?)el.Attribute("content-desc") ?? "",
            Package = (string?)el.Attribute("package") ?? "",
            Left = l, Top = t, Right = r, Bottom = b,
            BoundsRaw = (string?)el.Attribute("bounds") ?? "",
            Clickable = Bool(el, "clickable"),
            Enabled = BoolDefaultTrue(el, "enabled"),
            Checked = Bool(el, "checked"),
            Scrollable = Bool(el, "scrollable"),
            Selected = Bool(el, "selected"),
            Password = Bool(el, "password"),
        };
        foreach (var child in el.Elements("node"))
            node.Children.Add(Convert(child));
        return node;
    }

    private static bool Bool(XElement el, string name)
        => string.Equals((string?)el.Attribute(name), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>enabled 缺省视为可用：老版本 dump 偶尔不带这个属性。</summary>
    private static bool BoolDefaultTrue(XElement el, string name)
    {
        var v = (string?)el.Attribute(name);
        return v == null || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解析 `[x1,y1][x2,y2]`；格式不对时全给 0，不抛。</summary>
    public static (int L, int T, int R, int B) ParseBounds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (0, 0, 0, 0);
        var nums = new List<int>();
        var sb = new StringBuilder();
        foreach (char c in raw!)
        {
            if (char.IsDigit(c) || (c == '-' && sb.Length == 0)) { sb.Append(c); continue; }
            if (sb.Length > 0)
            {
                if (int.TryParse(sb.ToString(), out int n)) nums.Add(n);
                sb.Clear();
            }
        }
        if (sb.Length > 0 && int.TryParse(sb.ToString(), out int last)) nums.Add(last);
        if (nums.Count < 4) return (0, 0, 0, 0);
        return (nums[0], nums[1], nums[2], nums[3]);
    }

    /// <summary>整棵树的节点数（给状态栏显示）。</summary>
    public static int CountNodes(List<AndroidUiNode> roots)
        => roots.Sum(r => r.Walk().Count());

    /// <summary>
    /// 截屏：`adb exec-out screencap -p` 直接吐 PNG 字节。
    /// 用 exec-out 而不是 shell，避免 Windows 下 CRLF 把二进制流改坏。
    /// </summary>
    public static byte[]? Screenshot(string adbPath, string? serial, int timeoutMs = 20000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adbPath,
                Arguments = $"{SerialArg(serial)}exec-out screencap -p",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process? p = Process.Start(psi);
            if (p == null) return null;

            using var buffer = new MemoryStream();
            // 读流必须也带超时：只靠 WaitForExit 是不够的——如果 adb 卡住不关 stdout，
            // CopyTo 会永远阻塞，WaitForExit 根本轮不到执行，"超时"就成了摆设。
            // 后果不只是这次截图失败：RunAsync 的忙碌状态解不开，整排按钮会一直灰着。
            if (!TryCopyWithTimeout(p.StandardOutput.BaseStream, buffer, timeoutMs))
            {
                try { p.Kill(true); } catch { /* 已退出 */ }
                return null;
            }
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { /* 已退出 */ }
                return null;
            }
            byte[] bytes = buffer.ToArray();
            // PNG 签名：\x89PNG。拿不到就说明 adb 报了错（设备掉线等），别把错误文本当图显示
            if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != 0x50) return null;
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>安装 APK（-r 覆盖安装，-d 允许降级）。真机自测时省得到命令行敲。</summary>
    public static (bool Ok, string Message) Install(string adbPath, string? serial, string apkPath, int timeoutMs = 120000)
    {
        if (!File.Exists(apkPath)) return (false, "APK 不存在：" + apkPath);

        // 中文/日文路径下 adb install 会失败（Windows 版把路径按 ANSI 转，
        // 报 "Failed to stat" 或 "cannot open file"）。用户的工程十有八九在中文目录里
        // （比如 E:\工程源文件\...\build\outputs\apk\debug\app-debug.apk），
        // 所以路径不是纯 ASCII 时先复制到临时目录再装。APK 通常几十 MB，复制远比装不上便宜。
        string installPath = apkPath;
        string? tempCopy = null;
        if (NeedsAsciiCopy(apkPath))
        {
            tempCopy = Path.Combine(AsciiTempDir(), $"qscope_install_{Guid.NewGuid():N}.apk");
            try
            {
                File.Copy(apkPath, tempCopy, overwrite: true);
                installPath = tempCopy;
            }
            catch (Exception ex)
            {
                return (false, "APK 路径含非 ASCII 字符，需要先复制到临时目录，但复制失败：" + ex.Message);
            }
        }

        try
        {
            var (code, output) = AndroidBridge.Run(
                adbPath, $"{SerialArg(serial)}install -r -d \"{installPath}\"", timeoutMs);
            bool ok = code == 0 && output.Contains("Success", StringComparison.OrdinalIgnoreCase);
            if (tempCopy != null)
                output += "\n（APK 路径含非 ASCII 字符，已先复制到临时目录再安装；装完成即删除副本）";
            return (ok, output);
        }
        finally
        {
            // 不管装成没成都要删：这个副本可能有几十 MB，留着会堆在 %TEMP%
            if (tempCopy != null)
            {
                try { File.Delete(tempCopy); } catch { /* 被占用就留给系统清理 */ }
            }
        }
    }

    /// <summary>
    /// 带超时的流复制。
    ///
    /// 单独抽出来是因为它是**唯一能测到"阻塞不返回"这个 bug 类**的地方：
    /// 直接测 Screenshot 需要一个真的会卡住的 adb，而这里喂一个永不返回的 Stream 就行。
    /// 语义：超时返回 false，且不强杀调用方线程（后台任务留着自生自灭，
    /// 由调用方 Kill 进程让流断掉，那个任务随之结束）。
    /// </summary>
    public static bool TryCopyWithTimeout(Stream source, Stream target, int timeoutMs)
    {
        Task copy = Task.Run(() =>
        {
            try { source.CopyTo(target); }
            catch { /* 进程被 kill 时流会断，交给调用方判定结果 */ }
        });
        return copy.Wait(timeoutMs);
    }

    /// <summary>
    /// 这个路径要不要先复制到 ASCII 临时路径。
    /// 只判非 ASCII：空格由命令行引号处理，真出问题的是编码转换。
    /// 纯函数，可测。
    /// </summary>
    public static bool NeedsAsciiCopy(string? path)
        => !string.IsNullOrEmpty(path) && path!.Any(c => c > 0x7F);

    /// <summary>
    /// 找一个纯 ASCII 的临时目录。
    /// 直接用 Path.GetTempPath() 不够：**用户名是中文时临时目录本身也是中文**
    /// （C:\Users\张三\AppData\Local\Temp），复制过去照样装不上。
    /// 这时退到 ProgramData 下——那里和用户名无关。
    /// </summary>
    public static string AsciiTempDir()
    {
        string temp = Path.GetTempPath();
        if (!NeedsAsciiCopy(temp)) return temp;

        try
        {
            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "QScope", "tmp");
            Directory.CreateDirectory(fallback);
            return NeedsAsciiCopy(fallback) ? temp : fallback;
        }
        catch
        {
            // 建不出来（没权限）就还是用原临时目录：至少比完全不复制强
            return temp;
        }
    }

    /// <summary>
    /// 点一下某个坐标（控件中心）。用 `input tap`，
    /// 相当于用户手指点下去——它走的是真实的触摸分发，不是"调用控件的点击回调"，
    /// 所以能验证到「这个控件到底有没有接住点击」。
    /// </summary>
    public static (bool Ok, string Message) Tap(string adbPath, string? serial, int x, int y)
    {
        var (code, output) = AndroidBridge.Run(adbPath, $"{SerialArg(serial)}shell input tap {x} {y}", 8000);
        return (code == 0, code == 0 ? $"已点击 ({x}, {y})" : output);
    }

    /// <summary>
    /// 长按：`input swipe` 用相同起止点 + 时长就是长按（adb 没有单独的 longpress）。
    /// 时长取 600ms，比系统默认的长按阈值长一点，保证触发。
    /// </summary>
    public static (bool Ok, string Message) LongPress(string adbPath, string? serial, int x, int y, int ms = 600)
    {
        var (code, output) = AndroidBridge.Run(
            adbPath, $"{SerialArg(serial)}shell input swipe {x} {y} {x} {y} {ms}", 10000);
        return (code == 0, code == 0 ? $"已长按 ({x}, {y})" : output);
    }
}
