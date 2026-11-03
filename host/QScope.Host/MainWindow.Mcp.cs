// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QScope.Host.Models;
using QScope.Host.Services;
namespace QScope.Host;

// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
// MainWindow 的 partial 拆分（OPT-044）：MCP 反向通道（快照导出 / 命令轮询 / 工具执行）
// 只做剪切-粘贴，不改任何逻辑；所有实例成员与主文件共享同一个 partial 类。
public partial class MainWindow : Window
{
    /// <summary>
    /// 本次 QScope 会话的一次性令牌，随快照导出、随命令校验。
    ///
    /// 为什么需要：命令目录 `%TEMP%\qscope-mcp\commands` 是本机任何进程都能写的，
    /// 只靠"文件出现就执行"，别的程序（或上一会话遗留的脚本）丢一个 JSON 进来
    /// 就能让 QScope 停掉用户正在跑的目标程序。令牌把"能写目录"抬到"知道本次令牌"。
    /// 说明白它挡不住什么：本机进程只要读得到 tree.json 就能读到令牌，这是文件协议的
    /// 固有上限；真正的安全边界是 save_patch 的确认弹窗（写源码必须人手点一次）。
    /// </summary>
    // 令牌放在 McpSession 里共用：安卓模式写快照时也要带上同一个，
    // 否则两个模式各持一套，命令会被对方的令牌判成"上一会话的残留"。
    private string _mcpToken => Services.McpSession.Token;

    // ---- MCP 开关的快照缓存 ----
    private DateTime _mcpFlagStamp = DateTime.MinValue;
    private bool _mcpFlagValue;
    private bool _mcpFlagPrimed;

    /// <summary>
    /// 读「MCP 是否启用」，但不在每次轮询时读盘。
    ///
    /// PollMcpCommands 每秒跑一次，而 AppSettings.Load() 内部会 CreateDirectory +
    /// 读文件 + 反序列化——一次 MCP 用过之后，这就是每个会话常驻的每秒一次磁盘操作。
    /// 这里只 stat settings.json 的写入时间：用户在 MCP 窗口里改了开关，文件 mtime 立刻变，
    /// 下一次轮询就生效。
    /// 注意：故意不用 AppSettings 里的路径属性——那个 getter 自己会 CreateDirectory。
    /// </summary>
    private bool McpEnabledCached()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope", "settings.json");
            var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (_mcpFlagPrimed && stamp == _mcpFlagStamp) return _mcpFlagValue;
            _mcpFlagValue = Services.AppSettings.Load().McpEnabled;
            _mcpFlagStamp = stamp;
            _mcpFlagPrimed = true;
            return _mcpFlagValue;
        }
        catch
        {
            return false;   // 读不到就按关闭处理：MCP 是附加能力，不能影响主界面
        }
    }

    // ---- MCP 通道的诊断（同类问题只提示一次） ----
    private readonly HashSet<string> _mcpWarned = new(StringComparer.Ordinal);

    /// <summary>
    /// MCP 相关失败原来全是 `catch { }`：快照没导出、轮询挂了，界面上一点痕迹都没有，
    /// 用户只会看到"客户端读不到树"，然后没法反馈任何有用信息。
    /// 这里按 tag 只提示一次——不能每帧刷屏，但也不能一声不响。
    /// </summary>
    private void WarnMcp(string tag, string msg)
    {
        if (!_mcpWarned.Add(tag)) return;
        AppendLog($"[mcp] {msg}（同类问题只提示一次）");
    }

    /// <summary>
    /// 把树快照写成 MCP 服务端可读的 JSON。失败不中断主界面，但要留一行可诊断的日志。
    /// </summary>
    private void ExportMcpSnapshot(TreeSnapshot snap)
    {
        try
        {
            // 开关读缓存而不是 _settings：MCP 窗口里改开关后，下一次抓树就生效
            if (!McpEnabledCached()) return;
            if (snap.Windows == null || snap.Windows.Count == 0) return;

            WriteMcpFile("tree.json", new
            {
                mode = "qt",
                token = _mcpToken,
                reason = snap.Reason,
                pid = snap.Pid,
                workdir = snap.Workdir,
                windows = snap.Windows,
            });
        }
        catch (Exception ex) { WarnMcp("export-qt", "导出 Qt 树快照失败：" + ex.Message); }
    }

    /// <summary>网页模式的树快照（同一个 tree.json，mode=web 区分 schema）。</summary>
    internal void ExportMcpWebSnapshot(Web.WebNode tree, string page, string title)
    {
        try
        {
            if (!McpEnabledCached()) return;
            WriteMcpFile("tree.json", new
            {
                mode = "web",
                token = _mcpToken,
                page,
                title,
                windows = new[] { tree },
            });
        }
        catch (Exception ex) { WarnMcp("export-web", "导出网页树快照失败：" + ex.Message); }
    }

    /// <summary>统一写入：临时文件 + rename，防 MCP 客户端读到半份 JSON。</summary>
    private void WriteMcpFile(string name, object payload)
    {
        var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp");
        Directory.CreateDirectory(dir);
        var final = Path.Combine(dir, name);
        var tmp = final + ".tmp";
        File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(payload,
            new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = false,
                MaxDepth = 256,   // 深层嵌套的 UI 树（复杂对话框 50+ 层）不能在默认 64 上截断
                // LinkNode / WebTreeMerge 会建 Parent 回指，忽略循环引用只写树本身
                ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
            }));
        if (File.Exists(final)) File.Delete(final);
        File.Move(tmp, final);
    }

    private System.Windows.Threading.DispatcherTimer? _mcpPollTimer;

    private sealed record McpCommand(string Id, string Tool, System.Text.Json.JsonElement Args, string? Token);

    /// <summary>写回类工具的反向通道轮询，进程级常驻（内部自判开关与状态）。</summary>
    private void EnsureMcpPoller()
    {
        if (_mcpPollTimer != null) return;
        _mcpPollTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _mcpPollTimer.Tick += (_, _) => PollMcpCommands();
        _mcpPollTimer.Start();

        // 启动时清掉上一次会话残留的命令/结果文件：否则本次启动的第一轮轮询
        // 会执行陈旧命令（比如上次手测留下的 save_patch，一打开软件就弹保存确认窗）
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp", "commands");
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "*.json"))
                    File.Delete(f);
        }
        catch { /* 清理失败无害，轮询自会处理 */ }
    }

    /// <summary>
    /// MCP 写回类工具的反向通道：服务端把命令写进 %TEMP%\qscope-mcp\commands\cmd-*.json，
    /// 这里 1 秒一轮取出执行、结果写 result-*.json。
    /// 轮询跑在 UI 线程（DispatcherTimer）——set_property 直接走 _session，
    /// save_patch 走保存流程（可能弹确认窗；模态循环不影响 DispatcherTimer）。
    /// </summary>
    private void PollMcpCommands()
    {
        try
        {
            // 顺序有讲究：先查命令目录（存在才可能有活干），再读开关——
            // 否则闲置状态下每秒都要 stat 一次 settings.json，纯浪费磁盘
            var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp", "commands");
            if (!Directory.Exists(dir)) return;
            if (!McpEnabledCached()) return;
            foreach (var file in Directory.GetFiles(dir, "cmd-*.json"))
            {
                McpCommand? cmd = null;
                try { cmd = System.Text.Json.JsonSerializer.Deserialize<McpCommand>(File.ReadAllText(file)); }
                catch { File.Delete(file); continue; }
                if (cmd == null || string.IsNullOrWhiteSpace(cmd.Id)) { File.Delete(file); continue; }

                string result;
                if (!string.Equals(cmd.Token, _mcpToken, StringComparison.Ordinal))
                {
                    // 令牌不对：可能来自上一会话（QScope 重启过）或别的程序。一律不执行，
                    // 并回一条能指导下一步的话——静默丢弃会让客户端以为工具坏了。
                    result = "拒绝执行：会话令牌不匹配。QScope 可能重启过，"
                             + "请让用户重新抓一次元素树（Tree 刷新）后再调用。";
                }
                else
                {
                    try
                    {
                        result = cmd.Tool switch
                        {
                            "set_property" => McpSetProperty(cmd.Args),
                            "save_patch" => McpSavePatch(),
                            "screenshot" => McpScreenshot(cmd.Args),
                            "find_nodes" => McpFindNodes(cmd.Args),
                            "undo" => McpUndo(),
                            "reload" => McpReload(),
                            "start_app" => McpStartApp(),
                            "stop_app" => McpStopApp(),
                            "open_in_editor" => McpOpenInEditor(cmd.Args),
                            "android_tree" => McpAndroidTree(cmd.Args),
                            _ => $"未知工具：{cmd.Tool}",
                        };
                    }
                    catch (Exception ex) { result = "执行失败：" + ex.Message; }
                }

                var resultFile = Path.Combine(dir, $"result-{cmd.Id}.json");
                var tmp = resultFile + ".tmp";
                bool ok = !(result.StartsWith("执行失败") || result.StartsWith("拒绝执行"));
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(
                    new { id = cmd.Id, tool = cmd.Tool, ok, result }));
                if (File.Exists(resultFile)) File.Delete(resultFile);
                File.Move(tmp, resultFile);
                File.Delete(file);
            }
        }
        catch (Exception ex) { WarnMcp("poll", "MCP 命令轮询失败：" + ex.Message); }
    }


    /// <summary>按 id 在当前控件树里递归找节点（MCP screenshot / open_in_editor 用）。</summary>
    private UiNode? FindUiNodeById(string id)
    {
        foreach (var root in _rootList)
        {
            if (root.Id == id) return root;
            var found = FindUiNodeIn(root, id);
            if (found != null) return found;
        }
        return null;
    }

    private static UiNode? FindUiNodeIn(UiNode node, string id)
    {
        foreach (var kid in node.Kids)
        {
            if (kid.Id == id) return kid;
            var found = FindUiNodeIn(kid, id);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>按条件搜索节点（MCP find_nodes）：返回 id / 类名 / 标题 / 源码位置。</summary>
    private List<UiNode> FindUiNodes(string? cls, string? text, string? objectName, int limit)
    {
        var result = new List<UiNode>();
        void Walk(UiNode n)
        {
            if (result.Count >= limit) return;
            if ((cls == null || n.Cls == cls)
                && (text == null || (n.Name ?? "").Contains(text, StringComparison.OrdinalIgnoreCase))
                && (objectName == null || n.ObjectName == objectName))
                result.Add(n);
            foreach (var kid in n.Kids) Walk(kid);
        }
        foreach (var root in _rootList) Walk(root);
        return result;
    }


    /// <summary>
    /// 对指定节点截图：交给探针用 Qt 的 grab() 渲染，宿主只等文件落地。
    ///
    /// 不再用 GDI CopyFromScreen，两个真实问题：
    /// · Qt 报的坐标是**设备无关像素**，GDI 吃物理像素 —— 125%/150% 缩放下截到的是
    ///   偏移且裁切的区域（以前 MCP 窗口里那句"高 DPI 下可能偏移"就是这个）；
    /// · 目标窗口被别的窗口挡住或最小化时，屏幕截图拿到的是别人的画面。
    /// 探针的渲染路径两个问题都不存在，还顺带能在后台窗口上工作。
    /// </summary>
    private string McpScreenshot(System.Text.Json.JsonElement args)
    {
        string Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() ?? "" : "";
        var nodeId = Get("nodeId");
        var node = string.IsNullOrWhiteSpace(nodeId) ? _selected : FindUiNodeById(nodeId);
        if (node == null)
            return "没找到该节点（nodeId 需来自最新的 get_tree；或先在 QScope 里选中一个控件）";
        if (_mode != "pyqt" || !_session.IsRunning)
            return "截图仅支持运行中的 PyQt 工程（网页模式请直接看内嵌浏览器）";

        var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp", "shots");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, node.Id + ".png");
        try { if (File.Exists(file)) File.Delete(file); } catch { /* 删不掉就让探针覆盖 */ }
        // node.Id 的首字符是模式前缀（q），SET 用余下的 hexid，与 set_property 同一约定
        _session.SendCommand($"SHOT:{node.Id[1..]}:{file}");

        // 探针命令队列 100ms 消化一次，正常 150ms 内出图。这里跑在 UI 线程
        // （MCP 轮询就是 DispatcherTimer），所以上限压到 1.5 秒：最坏冻 1.5 秒，
        // 比让 AI 拿到一张错位/别人的图要强。
        var deadline = DateTime.UtcNow.AddMilliseconds(1500);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(file)) return file;
            Thread.Sleep(25);
        }
        return "截图超时：探针 1.5 秒内没有产出画面（控件可能已被销毁或尺寸为 0）";
    }

    /// <summary>按条件搜索节点（MCP find_nodes）。</summary>
    private string McpFindNodes(System.Text.Json.JsonElement args)
    {
        string? Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() : null;
        int limit = 40;
        if (args.TryGetProperty("limit", out var lim) && lim.TryGetInt32(out var n)) limit = Math.Clamp(n, 1, 200);
        var nodes = FindUiNodes(Get("cls"), Get("text"), Get("objectName"), limit);
        if (nodes.Count == 0) return "没有匹配的节点。";
        var rows = nodes.Select(n =>
            $"{n.Id}  {n.Cls}  {n.Name}  objectName={n.ObjectName}  {n.SrcPath}");
        return string.Join("\n", rows);
    }

    /// <summary>
    /// MCP：抓一次安卓界面树并落快照（`android.json`）。
    /// args: { serial?, package? }
    ///
    /// 注意这是同步执行：轮询跑在 UI 线程上，`uiautomator dump` 一般 1~2 秒，
    /// 期间界面会短暂停顿。超时压到 10 秒，宁可报失败也不让 AI 调用把界面卡住 20 秒。
    /// </summary>
    private string McpAndroidTree(System.Text.Json.JsonElement args)
    {
        string? Get(string key)
            => args.ValueKind == System.Text.Json.JsonValueKind.Object
               && args.TryGetProperty(key, out var el)
               && el.ValueKind == System.Text.Json.JsonValueKind.String
                ? el.GetString()
                : null;

        string? adb = AndroidBridge.LocateAdb();
        if (adb == null)
            return "执行失败：没找到 adb.exe。请安装 Android SDK，或把 platform-tools 所在目录加进 PATH。";

        string? serial = Get("serial");
        var (xml, message) = AndroidUiDump.Dump(adb, serial, 10000);
        if (xml == null) return "执行失败：" + message;

        var roots = AndroidUiDump.Parse(xml);
        int count = AndroidMcpBridge.WriteSnapshot(serial, Get("package"), roots, _mcpToken);
        return count == 0
            ? "抓到了 XML 但解析出 0 个节点：屏幕可能是空的，或这台设备的 ROM 限制了 uiautomator。"
            : $"ok：{count} 个节点（{(string.IsNullOrWhiteSpace(serial) ? "默认设备" : serial)}）。用 get_android_tree 读取。";
    }

    private string McpUndo()
    {
        if (_inLibrary || _current == null) return "请先打开一个工程";
        UndoLastChange();
        return "ok：已撤销上一条改动";
    }

    private string McpReload()
    {
        if (_mode == "web") { _web.ReloadPage(); return "ok：网页已刷新（导航完成后自动重抓树）"; }
        if (!_session.IsRunning) return "PyQt 工程未运行";
        _session.SendCommand("TREE");
        return "ok：已请求重抓控件树";
    }

    private string McpStartApp()
    {
        if (_session.IsRunning) return "目标程序已在运行";
        if (_mode == "web") return "网页模式没有「启动」概念，打开工程即加载";
        BtnStart_Click(this, new RoutedEventArgs());
        return "ok：启动流程已触发";
    }

    private string McpStopApp()
    {
        if (!_session.IsRunning) return "目标程序未在运行";
        BtnStop_Click(this, new RoutedEventArgs());
        return "ok：停止流程已触发";
    }

    private string McpOpenInEditor(System.Text.Json.JsonElement args)
    {
        string Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() ?? "" : "";
        var nodeId = Get("nodeId");
        var node = string.IsNullOrWhiteSpace(nodeId) ? _selected : FindUiNodeById(nodeId);
        if (node == null || string.IsNullOrEmpty(node.SrcPath))
            return "该节点没有源码位置（可能创建于工程外的代码）";
        OpenInVsCode(node.SrcPath);
        return "ok：已在编辑器中打开 " + node.SrcPath;
    }

    private static string VersionTextSafe()
    {
        try
        {
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch { return "0.0"; }
    }

    private string McpSetProperty(System.Text.Json.JsonElement args)
    {
        string Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() ?? "" : "";
        var nodeId = Get("nodeId");
        var prop = Get("prop");
        var value = Get("value");
        if (nodeId.Length < 2 || prop.Length == 0) return "参数需要 nodeId / prop / value";
        if (_mode != "pyqt" || !_session.IsRunning) return "PyQt 工程未运行（set_property 仅支持 PyQt 模式）";
        // 与属性面板同一约定：id 首字符是模式前缀，SET 用余下的 hexid
        _session.SendCommand($"SET:{nodeId[1..]}:{prop}:{value}");
        Services.Telemetry.Track("MCP set_property");
        return $"ok：已发送 SET {prop}（改动会记入改动历史，源码回写仍需确认）";
    }

    private string McpSavePatch()
    {
        if (_mode == "web") { _web.SaveAll(); return "ok：网页保存流程已触发（如弹出预览窗，请在 QScope 里确认）"; }
        if (_selected == null) return "请先在 QScope 的树里选中一个控件（保存以选中控件所在文件为目标）";
        if (!_session.IsRunning) return "PyQt 工程未运行";
        BtnSaveAll_Click(this, new RoutedEventArgs());
        return "ok：保存流程已触发（如弹出确认窗，请在 QScope 里确认）";
    }

    private ScrollViewer? FindTreeScrollViewer()
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(Tree); i++)
        {
            var child = VisualTreeHelper.GetChild(Tree, i);
            if (child is ScrollViewer sv) return sv;
            var deep = FindScrollViewer(child);
            if (deep != null) return deep;
        }
        return null;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer sv) return sv;
            var result = FindScrollViewer(child);
            if (result != null) return result;
        }
        return null;
    }
}
