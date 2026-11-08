// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using QScope.Host;
using QScope.Sdk;

namespace WpfHostSmoke;

/// <summary>
/// 宿主链路冒烟：不是直接 new WpfProbeSession，而是走 MainWindow 的真实路径——
/// 设置工程态 → 按 kind 切会话 → 触发启动 → 宿主收树/渲染 → 宿主协议改属性 → 缩略图 → 停止。
/// 覆盖 WpfSmoke 覆盖不到的部分（SwitchProbeSession / AttachSession / RenderTree）。
/// </summary>
internal static class Program
{
    private static int _pass;
    private static int _fail;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        string fixture = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "..", "..", "tests", "fixtures", "wpf_demo"));
        if (!Directory.Exists(fixture)) { Console.WriteLine("找不到 fixture：" + fixture); return 2; }

        string temp = Path.Combine(Path.GetTempPath(), "wpf-host-" + Guid.NewGuid().ToString("N")[..8]);
        CopyDir(fixture, temp);

        // 宿主启动会把工程写进 %APPDATA%\QScope\projects。
        // 测试结束后必须原样还原，否则用户工程库里会堆满 wpf-host-smoke 垃圾卡片。
        string projectsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QScope", "projects");

        // 上一次被 timeout 杀掉的运行可能来不及还原：先清掉同名残留（只认测试专用名字）
        try
        {
            if (Directory.Exists(projectsDir))
            {
                foreach (string f in Directory.GetFiles(projectsDir, "*.json"))
                {
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
                        if (doc.RootElement.TryGetProperty("Name", out var nm)
                            && nm.GetString() == "wpf-host-smoke")
                            File.Delete(f);
                    }
                    catch { }
                }
            }
        }
        catch { }

        var projectsBackup = Directory.Exists(projectsDir)
            ? Directory.GetFiles(projectsDir).ToDictionary(x => Path.GetFileName(x)!, File.ReadAllBytes)
            : new Dictionary<string, byte[]>();

        var app = new App();
        app.InitializeComponent();          // 只加载资源，不 Run
        // 没有 Application.Run 时 SynchronizationContext 是空的：async void 的续体会跑到线程池，
        // 一碰 UI 就报“另一个线程拥有该对象”。手动装一个 Dispatcher 上下文。
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var win = new MainWindow();         // 只构造，不 Show

        int treeCount = 0;
        try
        {
            // ---- 真的走“点工程卡片”：OpenProjectRecord 内部会做包可用性检查 + 按 kind 切会话 ----
            var rec = new ProjectRecord
            {
                Path = temp,
                Name = "wpf-host-smoke",
                Kind = "wpf",
                Entry = "WpfDemo.csproj",
            };
            Set(win, "_inLibrary", true);   // 从工程库进来，避免触发“离开当前工程”的确认框
            Call(win, "OpenProjectRecord", rec);
            bool opened = PumpUntil(() => string.Equals(Field(win, "_workdir") as string, temp, StringComparison.OrdinalIgnoreCase), 8_000);
            Check("宿主：打开 WPF 工程未被误判为“包未加载”", opened,
                (Field(win, "_workdir") as string) ?? "null");
            if (!opened) return FinishAndRestore(projectsDir, projectsBackup, temp);

            var propsDef = (System.Windows.Controls.ColumnDefinition)Field(win, "PropsColDef");
            var treeDef = (System.Windows.Controls.ColumnDefinition)Field(win, "TreeColDef");
            Check("布局：无非浏览器时属性列固定 360",
                propsDef.Width.IsAbsolute && Math.Abs(propsDef.Width.Value - 360) < 0.1,
                propsDef.Width.ToString());
            Check("布局：控件树吃剩余宽度", treeDef.Width.IsStar, treeDef.Width.ToString());
            Check("布局：最小窗口宽不再被属性列 400 撑大", win.MinWidth < 900, win.MinWidth.ToString("0"));


            var session = (IProbeSession)Field(win, "_session");
            Check("宿主：按 kind 切到 WPF 会话", session.GetType().Name.Contains("WpfProbe", StringComparison.Ordinal),
                session.GetType().Name);
            session.OnTree += _ => treeCount++;

            // ---- 真实启动入口（async void，靠下面泵 Dispatcher） ----
            Call(win, "BtnStart_Click", win, new RoutedEventArgs());
            bool gotTree = PumpUntil(() => treeCount > 0 && RootCount(win) > 0, 20_000);
            Check("宿主：启动后收到并渲染树", gotTree, $"tree={treeCount} roots={RootCount(win)}");

            var roots = (ObservableCollection<UiNode>)Field(win, "_rootList");
            var nodes = Flatten(roots).ToList();
            Check("宿主：树里有命名按钮", nodes.Any(n => n.ObjectName == "BtnPrimary"),
                string.Join(",", nodes.Take(8).Select(n => n.Cls)));
            Check("宿主：树里没有模板碎片", nodes.All(n => n.Cls is not ("ContentPresenter" or "TextBoxView" or "AdornerLayer")));

            // ---- 真实属性面板：渲染 → 改 TextBox → debounce 提交 → 回树 ----
            var title = nodes.First(n => n.ObjectName == "TxtTitle");
            Call(win, "RenderPropsCore", title);
            var props = (System.Windows.Controls.Panel)Field(win, "PropsPanel");
            var textBox = All<System.Windows.Controls.TextBox>(props)
                .FirstOrDefault(t => t.Text == "WPF 探针样本");
            Check("面板：文本编辑器可编辑", textBox != null);
            Check("面板：TextBlock 背景色可编辑", HasText(props, "背景色"));
            Check("面板：悬浮色编辑器出现", HasText(props, "悬浮背景"));
            Check("面板：WPF 不再出现 Qt 专用文案", !HasText(props, "Qt 内部创建"));
            Check("面板：源码定位显示 XAML 文件:行号", HasText(props, "MainWindow.xaml:"));

            if (textBox != null) textBox.Text = "面板改的";
            // 等到「TxtTitle 的 Name 真的变成新值」再断言，而不是只等「树计数增加」：
            // 计数 +1 可能是另一次推送（选中态、预览刷新），目标节点还没更新，
            // 断言就会假红（OPT-073：3 次跑挂 1 次）。
            bool changed = PumpUntil(
                () => Flatten(roots).FirstOrDefault(n => n.ObjectName == "TxtTitle")?.Name == "面板改的",
                8_000);
            var afterTitle = Flatten(roots).FirstOrDefault(n => n.ObjectName == "TxtTitle");
            Check("面板：改文本后树里保持新值（不弹回）",
                changed && afterTitle?.Name == "面板改的", afterTitle?.Name ?? "null");

            // 背景色：改用有 Background 的 Button，验证“改了不弹回”
            var btn = nodes.First(n => n.ObjectName == "BtnPrimary");
            Call(win, "RenderPropsCore", btn);
            var btnProps = (System.Windows.Controls.Panel)Field(win, "PropsPanel");
            var bgBox = EditorFor(btnProps, "背景色");
            Check("面板：Button 背景色编辑器存在", bgBox != null);
            int beforeBg = treeCount;
            if (bgBox != null) bgBox.Text = "#102030";
            bool bgChanged = PumpUntil(() => Flatten(roots)
                .Any(n => n.ObjectName == "BtnPrimary" && n.Bg == "#102030"), 8_000);
            var bgNode = Flatten(roots).FirstOrDefault(n => n.ObjectName == "BtnPrimary");
            Check("面板：改背景色后保持（不弹回）",
                bgChanged && bgNode?.Bg == "#102030", bgNode?.Bg ?? "null");

            Check("宿主：标题显示未保存计数",
                ((System.Windows.Controls.TextBlock)Field(win, "TxtProjectName")).Text.Contains("未保存"),
                ((System.Windows.Controls.TextBlock)Field(win, "TxtProjectName")).Text);

            // Button 圆角（受控模板）
            var radiusBox = EditorFor(btnProps, "圆角");
            Check("面板：Button 圆角可编辑", radiusBox != null);
            if (radiusBox != null) radiusBox.Text = "6";
            bool radiusOk = PumpUntil(() => Flatten(roots)
                .Any(n => n.ObjectName == "BtnPrimary" && n.Radius == "6"), 8_000);
            Check("面板：Button 圆角生效", radiusOk,
                Flatten(roots).FirstOrDefault(n => n.ObjectName == "BtnPrimary")?.Radius ?? "null");

            // 阴影：面板勾选 → 运行时 Effect
            var shadowChk = CheckBoxFor(btnProps, "阴影");
            Check("面板：阴影开关存在", shadowChk != null);
            if (shadowChk != null) shadowChk.IsChecked = true;
            bool shadowOk = PumpUntil(() => Flatten(roots)
                .Any(n => n.ObjectName == "BtnPrimary" && n.HasShadow), 8_000);
            Check("面板：阴影生效", shadowOk);

            // TextBlock 背景（运行时包 Border）：重新渲染标题面板，别拿按钮的编辑器
            Call(win, "RenderPropsCore", title);
            var titlePanel = (System.Windows.Controls.Panel)Field(win, "PropsPanel");
            var titleBgBox = EditorFor(titlePanel, "背景色");
            int beforeTitleBg = treeCount;
            if (titleBgBox != null) titleBgBox.Text = "#334455";
            bool titleBgOk = PumpUntil(() => Flatten(roots)
                .Any(n => n.ObjectName == "TxtTitle" && n.Bg == "#334455"), 8_000);
            Check("面板：TextBlock 背景生效", titleBgOk,
                Flatten(roots).FirstOrDefault(n => n.ObjectName == "TxtTitle")?.Bg ?? "null");

            // WPF 样式段：内边距（上一段把面板切到标题了，这里重新渲染按钮）
            Call(win, "RenderPropsCore", btn);
            btnProps = (System.Windows.Controls.Panel)Field(win, "PropsPanel");
            var padBox = EditorFor(btnProps, "内边距");
            Check("面板：WPF 样式段有内边距", padBox != null);
            int beforePad = treeCount;
            if (padBox != null) padBox.Text = "20,6";
            bool padChanged = PumpUntil(() => Flatten(roots)
                .Any(n => n.ObjectName == "BtnPrimary" && n.Padding == "20,6,20,6"), 8_000);
            var padNode = Flatten(roots).FirstOrDefault(n => n.ObjectName == "BtnPrimary");
            var lastTree = (TreeSnapshot?)session.GetType()
                .GetField("_lastTree", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(session);
            var sessionPad = lastTree == null ? null : Flatten(lastTree.Windows ?? Enumerable.Empty<UiNode>()).FirstOrDefault(n => n.ObjectName == "BtnPrimary");
            Check("面板：改内边距后保持", padChanged && padNode?.Padding == "20,6,20,6",
                $"host={padNode?.Padding ?? "null"} probe={sessionPad?.Padding ?? "null"}");

            // ---- 选中预览：宿主 OnPreview 接线（真实界面选区走同一路径） ----
            var previewImage = (System.Windows.Controls.Image)Field(win, "PreviewImage");
            session.SendCommand($"SELECT:{title.Id[1..]}");
            bool previewOk = PumpUntil(() => previewImage.Source != null, 8_000);
            Check("宿主：选中后预览图显示", previewOk,
                previewImage.Source == null ? "null" : previewImage.Source.GetType().Name);

            // ---- 写回：宿主面板产生的改动 → PATCH_ALL → APPLY → XAML ----
            var patchTcs = new TaskCompletionSource<SourcePatch>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.OnPatch += p => patchTcs.TrySetResult(p);
            var patchLog = session.WaitForLogAsync("PATCH_ALL:", 8000);
            session.SendCommand("PATCH_ALL");
            PumpUntil(() => patchTcs.Task.IsCompleted, 5000);
            var patch = patchTcs.Task.IsCompleted ? patchTcs.Task.Result : null;
            Check("宿主：生成 XAML 补丁", patch?.MultiFiles?.Any(f => f.Edits is { Count: > 0 }) == true,
                patch == null ? "null" : string.Join(",", patch.MultiFiles?.Select(f => f.Edits?.Count) ?? new List<int?>()));

            var applyLog = session.WaitForLogAsync("APPLY_", 8000);
            session.SendCommand("APPLY");
            bool applied = applyLog.Wait(TimeSpan.FromSeconds(9)) && applyLog.Result?.Contains("APPLY_OK") == true;
            string xaml = File.ReadAllText(Path.Combine(temp, "MainWindow.xaml"));
            Check("宿主：写回包含新文本", applied && xaml.Contains("Text=\"面板改的\""), applied ? "no text" : "apply timeout");
            Check("宿主：写回包含新背景色", xaml.Contains("Background=\"#102030\""), "");
            Check("宿主：写回包含内边距", xaml.Contains("Padding=\"20,6\""), "");
            Check("宿主：写回 Button 阴影", xaml.Contains("<Button.Effect>") && xaml.Contains("<DropShadowEffect"), "");
            Check("宿主：写回 Button 圆角模板",
                xaml.Contains("CornerRadius=\"6\"") && xaml.Contains("<ControlTemplate TargetType=\"Button\">"), "");
            Check("宿主：写回 TextBlock 背景包 Border",
                xaml.Contains("<Border Background=\"#334455\">") && xaml.Contains("x:Name=\"TxtTitle\""), "");
            string xmlError = "";
            try { System.Xml.Linq.XDocument.Parse(xaml); }
            catch (Exception ex) { xmlError = ex.Message; }
            Check("宿主：写回 XAML 结构合法", xmlError.Length == 0, xmlError);

            // ---- 缩略图（首页卡片封面走同一个方法） ----
            string thumb = Path.Combine(Path.GetTempPath(), "wpf-host-thumb-" + Guid.NewGuid().ToString("N")[..8] + ".png");
            bool thumbOk = session.CaptureThumbnailAsync(thumb, 6000).GetAwaiter().GetResult();
            Check("宿主：缩略图抓取", thumbOk && File.Exists(thumb) && new FileInfo(thumb).Length > 2000,
                File.Exists(thumb) ? new FileInfo(thumb).Length.ToString() : "missing");
            try { File.Delete(thumb); } catch { }

            // ---- 停止 ----
            session.Stop();
            Check("宿主：停止后会话不运行", !session.IsRunning);
        }
        catch (Exception ex)
        {
            Check("宿主链路未抛异常", false, ex.ToString());
        }
        finally
        {
            try { ((IProbeSession)Field(win, "_session")).Stop(); } catch { }
            try { Directory.Delete(temp, true); } catch { }

            // 还原工程库：删掉本次新增、恢复被改写的条目
            try
            {
                if (Directory.Exists(projectsDir))
                {
                    foreach (string f in Directory.GetFiles(projectsDir))
                        if (!projectsBackup.ContainsKey(Path.GetFileName(f))) File.Delete(f);
                    foreach (var kv in projectsBackup)
                        File.WriteAllBytes(Path.Combine(projectsDir, kv.Key), kv.Value);
                }
            }
            catch { }
        }

        Console.WriteLine(_fail == 0 ? $"WPFHOSTSMOKE PASS（{_pass} 项）" : $"WPFHOSTSMOKE FAIL（{_fail} 失败）");
        return _fail == 0 ? 0 : 1;
    }

    private static int FinishAndRestore(string projectsDir, Dictionary<string, byte[]> backup, string temp)
    {
        try { Directory.Delete(temp, true); } catch { }
        try
        {
            foreach (string f in Directory.GetFiles(projectsDir))
                if (!backup.ContainsKey(Path.GetFileName(f))) File.Delete(f);
            foreach (var kv in backup)
                File.WriteAllBytes(Path.Combine(projectsDir, kv.Key), kv.Value);
        }
        catch { }
        Console.WriteLine(_fail == 0 ? $"WPFHOSTSMOKE PASS（{_pass} 项）" : $"WPFHOSTSMOKE FAIL（{_fail} 失败）");
        return _fail == 0 ? 0 : 1;
    }

    // ---------------- 反射与泵 ----------------

    // 字段不存在时返回 null；调用方一律强制转换后使用，找不到就是测试失败——保持这个约定。
    private static object Field(object target, string name)
        => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target)!;

    private static void Set(object target, string name, object value)
        => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(target, value);

    private static object? Call(object target, string name, params object[] args)
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var candidates = target.GetType().GetMethods(flags)
            .Where(m => m.Name == name && m.GetParameters().Length == args.Length)
            .ToList();
        var exact = candidates.FirstOrDefault(m => m.GetParameters()
            .Select((p, i) => p.ParameterType.IsInstanceOfType(args[i])).All(x => x));
        return (exact ?? candidates.FirstOrDefault())?.Invoke(target, args);
    }

    private static int RootCount(MainWindow win)
        => ((ObservableCollection<UiNode>)Field(win, "_rootList")).Count;

    private static IEnumerable<UiNode> Flatten(IEnumerable<UiNode> roots)
    {
        foreach (var n in roots)
        {
            yield return n;
            foreach (var c in Flatten(n.Children ?? new List<UiNode>())) yield return c;
        }
    }

    /// <summary>无消息循环时手动泵 Dispatcher，让 async void 的续体跑起来。</summary>
    private static bool PumpUntil(Func<bool> done, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            DoEvents();
            if (done()) return true;
            Thread.Sleep(30);
        }
        return done();
    }

    private static void DoEvents()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(src, dst));
        foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            string target = file.Replace(src, dst);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>离屏面板没有布局，视觉树可能还没连上：逻辑树优先，再看视觉树。</summary>
    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (object raw in System.Windows.LogicalTreeHelper.GetChildren(root))
        {
            if (raw is not DependencyObject child) continue;
            if (child is T t) yield return t;
            foreach (var d in All<T>(child)) yield return d;
        }
        if (root is not (System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)) yield break;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in All<T>(child)) yield return d;
        }
    }

    private static bool HasText(DependencyObject root, string text)
    {
        foreach (var t in All<System.Windows.Controls.TextBlock>(root))
            if ((t.Text ?? "").Contains(text, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>按行标签找同一行里的 TextBox：只看“这一行”的 Grid（一个 TextBox + 匹配标签）。</summary>
    private static System.Windows.Controls.CheckBox? CheckBoxFor(DependencyObject panel, string label)
    {
        foreach (var cb in All<System.Windows.Controls.CheckBox>(panel))
        {
            DependencyObject? cur = cb;
            while (cur != null)
            {
                if (cur is System.Windows.Controls.Grid g
                    && All<System.Windows.Controls.CheckBox>(g).Distinct().Count() == 1
                    && All<System.Windows.Controls.TextBlock>(g)
                        .Any(t => (t.Text ?? "").Contains(label, StringComparison.Ordinal)))
                    return cb;
                cur = System.Windows.LogicalTreeHelper.GetParent(cur)
                    ?? (cur is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                        ? System.Windows.Media.VisualTreeHelper.GetParent(cur) : null);
            }
        }
        return null;
    }

    private static System.Windows.Controls.TextBox? EditorFor(DependencyObject panel, string label)
    {
        foreach (var box in All<System.Windows.Controls.TextBox>(panel))
        {
            // 数值编辑器内部还有一层 Grid（输入框 + 上下按钮），要一路向上找到“标签所在的行”
            DependencyObject? cur = box;
            while (cur != null)
            {
                if (cur is System.Windows.Controls.Grid g
                    && All<System.Windows.Controls.TextBox>(g).Distinct().Count() == 1
                    && All<System.Windows.Controls.TextBlock>(g)
                        .Any(t => (t.Text ?? "").Contains(label, StringComparison.Ordinal)))
                    return box;
                cur = System.Windows.LogicalTreeHelper.GetParent(cur)
                    ?? (cur is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                        ? System.Windows.Media.VisualTreeHelper.GetParent(cur) : null);
            }
        }
        return null;
    }

    private static System.Windows.Controls.Grid? AncestorGrid(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is System.Windows.Controls.Grid g) return g;
            // 离屏面板未连接 PresentationSource，VisualTreeHelper 可能返回 null，逻辑树兜底
            node = System.Windows.LogicalTreeHelper.GetParent(node)
                ?? (node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(node)
                    : null);
        }
        return null;
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"  [{(ok ? "+OK" : "FAIL")}] {name}" + (ok || detail.Length == 0 ? "" : "：" + detail));
        if (ok) _pass++; else _fail++;
    }
}
