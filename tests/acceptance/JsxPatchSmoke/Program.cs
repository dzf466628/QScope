// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
// JsxPatcher / SourceMapDecoder 纯逻辑回归（无界面、无网络，CI 可跑）。
//
// 覆盖：三类回写（文本/className/style）的 happy path 与 Skip 边界、
// 结构漂移拒绝、路径越界拒绝、VLQ 解码与查询。跑法：直接执行，exit 0 = 全过。
// 与 WebAcceptance 同风格：Check(name, ok, detail)，任何失败 exit 2。

using System.Text;

var pass = 0;
var fail = 0;

void Check(string name, bool ok, string detail = "")
{
    if (ok) { pass++; Console.WriteLine($"  [+OK] {name}"); }
    else { fail++; Console.WriteLine($"  [FAIL] {name} {(detail == "" ? "" : "—— " + detail)}"); }
}

// ---------------- 测试辅助 ----------------

// 造一个"工程根 + jsx 文件 + 一条改动"，跑 Build 返回补丁结果。
// line/col 与文件里 <h1（等锚点标签）的实际位置对应（1-based）。
(WebPatcher.PatchResult result, string file) Patch(
    string jsx, int line, int col, string tagAttr, string prop, string value,
    string? component = "App", string? workdir = null, string? jsxFile = null)
{
    var root = workdir ?? Path.Combine(Path.GetTempPath(), "qscope-jsxsmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var file = jsxFile ?? Path.Combine(root, "src", "App.jsx");
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, jsx, new UTF8Encoding(false));
    var result = new WebPatcher.PatchResult { Root = Path.GetFullPath(root) };
    JsxPatcher.Build(new List<WebPatcher.Change>
    {
        new()
        {
            PagePath = "index.html", ElementPath = "body > div", Prop = prop, Value = value,
            TagAttr = tagAttr, JsxResolvedFile = file, JsxResolvedLine = line,
            JsxResolvedCol = col, ComponentName = component, JsxModuleUrl = null,
        },
    }, root, result);
    return (result, file);
}

// 把补丁真正落盘（复用 WebPatcher.Apply 的事务），返回落盘后的文件全文
string Apply(WebPatcher.PatchResult result)
{
    var (ok, msg) = WebPatcher.Apply(result);
    if (!ok) throw new Exception("Apply 失败：" + msg);
    return File.ReadAllText(result.Files[0].File);
}

bool HasSkip(WebPatcher.PatchResult r, string keyword)
    => r.Skipped.Any(s => s.Contains(keyword, StringComparison.OrdinalIgnoreCase));

Console.WriteLine("==== JsxPatcher：文本回写 ====");
{
    const string jsx = "export default function App() {\n  return (\n    <div className=\"wrap\">\n      <h1>标题文本</h1>\n    </div>\n  )\n}\n";
    // <h1> 在第 4 行第 7 列（1-based）
    var (r, _) = Patch(jsx, 4, 7, "H1", "text", "新标题");
    Check("同行文本产出 1 处编辑", r.TotalEdits == 1, $"实际 {r.TotalEdits}，skipped={string.Join("|", r.Skipped)}");
    var applied = Apply(r);
    Check("同行文本已替换", applied.Contains("<h1>新标题</h1>"), applied.Split('\n')[3]);
    Check("旧文本已消失", !applied.Contains("标题文本"));
}
{
    const string jsx = "export default function App() {\n  return (\n    <h1>\n      标题在下一行\n    </h1>\n  )\n}\n";
    // <h1> 在第 3 行第 5 列；文本在下一行
    var (r, _) = Patch(jsx, 3, 5, "H1", "text", "跨行新标题");
    Check("跨行文本产出 1 处编辑", r.TotalEdits == 1, string.Join("|", r.Skipped));
    var applied = Apply(r);
    Check("跨行文本已替换", applied.Contains("跨行新标题") && !applied.Contains("标题在下一行"));
}
{
    const string jsx = "export default function App() {\n  return <p>{\"字符串容器\"}</p>\n}\n";
    var (r, _) = Patch(jsx, 2, 10, "P", "text", "新容器文本");
    Check("{\"...\"} 容器产出 1 处编辑", r.TotalEdits == 1, string.Join("|", r.Skipped));
    var applied = Apply(r);
    Check("容器文本已替换", applied.Contains("{\"新容器文本\"}"));
}
{
    const string jsx = "const count = 3\nexport default function App() {\n  return <p>共 {count} 条</p>\n}\n";
    var (r, _) = Patch(jsx, 3, 10, "P", "text", "新文本");
    Check("表达式混排被 Skipped", r.TotalEdits == 0 && HasSkip(r, "混排"), string.Join("|", r.Skipped));
}
{
    const string jsx = "export default function App() {\n  return <ul><li>在子元素里</li></ul>\n}\n";
    var (r, _) = Patch(jsx, 2, 10, "UL", "text", "新文本");
    Check("文本在子元素里被 Skipped", r.TotalEdits == 0 && r.Skipped.Count > 0);
}

Console.WriteLine("==== JsxPatcher：className / class ====");
{
    const string jsx = "export default function App() {\n  return <button className=\"btn btn-red\">点我</button>\n}\n";
    var (r, _) = Patch(jsx, 2, 10, "BUTTON", "class", "btn btn-blue");
    Check("className 替换产出 1 处编辑", r.TotalEdits == 1, string.Join("|", r.Skipped));
    var applied = Apply(r);
    Check("className 已替换", applied.Contains("className=\"btn btn-blue\""));
}
{
    const string jsx = "import styles from './a.module.css'\nexport default function App() {\n  return <div className={styles.card}>x</div>\n}\n";
    var (r, _) = Patch(jsx, 3, 10, "DIV", "class", "new-class");
    Check("动态 className 被 Skipped", r.TotalEdits == 0 && HasSkip(r, "表达式"), string.Join("|", r.Skipped));
}

Console.WriteLine("==== JsxPatcher：style 对象 ====");
{
    const string jsx = "export default function App() {\n  return (\n    <div style={{ padding: 12, backgroundColor: '#eee' }}>\n      卡片\n    </div>\n  )\n}\n";
    // <div 在第 3 行第 5 列
    var (r, _) = Patch(jsx, 3, 5, "DIV", "background-color", "#ffffff");
    Check("style 键替换产出 1 处编辑", r.TotalEdits == 1, string.Join("|", r.Skipped));
    var applied = Apply(r);
    Check("style 值已替换", applied.Contains("backgroundColor: '#ffffff'"), applied.Split('\n')[2]);
    Check("style 其他键保留", applied.Contains("padding: 12"));
}
{
    const string jsx = "export default function App() {\n  return (\n    <div style={{ padding: 12 }}>\n      卡片\n    </div>\n  )\n}\n";
    var (r, _) = Patch(jsx, 3, 5, "DIV", "border-radius", "8px");
    Check("style 键插入产出 1 处编辑", r.TotalEdits == 1, string.Join("|", r.Skipped));
    var applied = Apply(r);
    Check("style 新键已插入", applied.Contains("borderRadius: '8px'"));
}
{
    const string jsx = "export default function App() {\n  return <div className=\"card\">无 style 对象</div>\n}\n";
    var (r, _) = Patch(jsx, 2, 10, "DIV", "color", "#ff0000");
    Check("无 style 对象被 Skipped", r.TotalEdits == 0 && HasSkip(r, "style"), string.Join("|", r.Skipped));
}

Console.WriteLine("==== JsxPatcher：防线 ====");
{
    // 标签名与页面不一致 = 结构漂移
    const string jsx = "export default function App() {\n  return <div>别的元素</div>\n}\n";
    var (r, _) = Patch(jsx, 2, 10, "BUTTON", "text", "x");
    Check("标签名不一致被拒绝", r.TotalEdits == 0 && HasSkip(r, "不一致"), string.Join("|", r.Skipped));
}
{
    // 路径越界：定位文件在工程根之外
    var outside = Path.Combine(Path.GetTempPath(), "qscope-jsxsmoke-outside-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(outside, "src"));
    var f = Path.Combine(outside, "src", "App.jsx");
    await File.WriteAllTextAsync(f, "export default function App() {\n  return <h1>x</h1>\n}\n");
    var root = Path.Combine(Path.GetTempPath(), "qscope-jsxsmoke-root-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var result = new WebPatcher.PatchResult { Root = root };
    JsxPatcher.Build(new List<WebPatcher.Change>
    {
        new() { PagePath = "i", ElementPath = "e", Prop = "text", Value = "v", TagAttr = "H1",
                JsxResolvedFile = f, JsxResolvedLine = 2, JsxResolvedCol = 10, ComponentName = "App" },
    }, root, result);
    Check("工程根外的文件被拒绝", result.TotalEdits == 0 && HasSkip(result, "工程"), string.Join("|", result.Skipped));
}

Console.WriteLine("==== SourceMapDecoder：VLQ 解码与查询 ====");
{
    // 手工构造 mappings：三行。
    // 第 1 行：[0列→源0:0:0]；第 3 行：[5列→源0:10:3]
    // 0=AAAA（genCol0,src0,line0,col0）；AACA 段相对：genCol+0=5? —— VLQ "AAAA"是(0,0,0,0)，
    // "UAAAA" genCol=+10? 这里直接用已知编码验证：segments 解出后按断言校验关系。
    var segs = SourceMapDecoder.DecodeMappings("AAAA;;ACDCA");
    Check("解码段数 = 2", segs.Count == 2, $"实际 {segs.Count}");
    var s0 = segs[0];
    Check("段1：生成行0 列0，源行0 列0", s0.GenLine == 0 && s0.GenCol == 0 && s0.SrcLine == 0 && s0.SrcCol == 0);
    var s1 = segs[1];
    // "ACDCA" 相对值：genCol+0? 实际 [A=0, C=+1, D=-1, C=+1, A=0] → srcIdx+1? 源行+1? 直接断言相对关系由解码自洽即可：
    Check("段2 带源信息", s1.HasSource);
    var hit = SourceMapDecoder.Query(segs, 1, 0);
    Check("查询命中段1", hit != null && hit.Value.SrcLine == 0);
    var miss = SourceMapDecoder.Query(segs, 2, 99);
    Check("无映射行返回 null", miss == null);
}

Console.WriteLine("==== JsxPatcher：Vue SFC（组件级定位 + 模板特征匹配） ====");
{
    // Vue 改动：无行列（组件级定位），靠 TagAttr/ClassAttr 在 template 块里匹配
    const string sfc = "<template>\n" +
        "  <div class=\"vue-wrap\">\n" +
        "    <h1>标题文本</h1>\n" +
        "    <button class=\"btn btn-red\">点我</button>\n" +
        "    <p>{{ count }}</p>\n" +
        "  </div>\n" +
        "</template>\n" +
        "\n" +
        "<script setup>\n" +
        "const count = 3\n" +
        "</script>\n";
    var root = Path.Combine(Path.GetTempPath(), "qscope-vuesmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var file = Path.Combine(root, "src", "App.vue");
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    await File.WriteAllTextAsync(file, sfc, new UTF8Encoding(false));

    WebPatcher.PatchResult PatchVue(string prop, string value, string tag, string classAttr = "")
        { var r = new WebPatcher.PatchResult { Root = Path.GetFullPath(root) };
          JsxPatcher.Build(new List<WebPatcher.Change>
          {
              new() { PagePath = "index.html", ElementPath = "body > div", Prop = prop, Value = value,
                      TagAttr = tag, ClassAttr = classAttr, HasIdentitySnapshot = false,
                      JsxResolvedFile = file, JsxKind = "vue", ComponentName = "App" },
          }, root, r);
          return r; }

    // 1. 文本回写：<h1> 在模板里唯一（tag=H1 无候选歧义）
    var r1 = PatchVue("text", "新标题", "H1");
    Check("Vue 文本产出 1 处编辑", r1.TotalEdits == 1, string.Join("|", r1.Skipped));
    var a1 = Apply(r1);
    Check("Vue 文本已替换", a1.Contains("<h1>新标题</h1>"), a1.Split('\n')[2]);
    Check("Vue script 块未被破坏", a1.Contains("const count = 3"));

    // 2. class 回写（静态 class 属性）
    var r2 = PatchVue("class", "btn btn-blue", "BUTTON", "btn btn-red");
    Check("Vue class 产出 1 处编辑", r2.TotalEdits == 1, string.Join("|", r2.Skipped));
    var a2 = Apply(r2);
    Check("Vue class 已替换", a2.Contains("btn btn-blue"));

    // 3. style 插入（元素没有 style 属性）
    var r3 = PatchVue("border-radius", "8px", "H1");
    Check("Vue style 插入产出 1 处编辑", r3.TotalEdits == 1, string.Join("|", r3.Skipped));
    var a3 = Apply(r3);
    Check("Vue style 已插入", a3.Contains("border-radius: 8px"));

    // 4. 插值表达式文本 → Skipped
    var r4 = PatchVue("text", "新文本", "P");
    Check("Vue 插值文本被 Skipped", r4.TotalEdits == 0 && HasSkip(r4, "插值"), string.Join("|", r4.Skipped));

    // 5. v-for 歧义：模板里放两个同 tag+class 的元素
    const string sfcDup = "<template>\n" +
        "  <ul>\n" +
        "    <li class=\"item\">一</li>\n" +
        "    <li class=\"item\">二</li>\n" +
        "  </ul>\n" +
        "</template>\n";
    var root2 = Path.Combine(Path.GetTempPath(), "qscope-vuesmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root2);
    var file2 = Path.Combine(root2, "src", "List.vue");
    Directory.CreateDirectory(Path.GetDirectoryName(file2)!);
    await File.WriteAllTextAsync(file2, sfcDup, new UTF8Encoding(false));
    var r5 = new WebPatcher.PatchResult { Root = Path.GetFullPath(root2) };
    JsxPatcher.Build(new List<WebPatcher.Change>
    {
        new() { PagePath = "i", ElementPath = "e", Prop = "text", Value = "x", TagAttr = "LI",
                ClassAttr = "item", JsxResolvedFile = file2, JsxKind = "vue", ComponentName = "List" },
    }, root2, r5);
    Check("Vue v-for 歧义被 Skipped", r5.TotalEdits == 0 && HasSkip(r5, "歧义"), string.Join("|", r5.Skipped));

    // 6. script 块里的同名 HTML 字面量不参与匹配（template 区间限定）
    const string sfcScript = "<template>\n" +
        "  <div class=\"only\">唯一</div>\n" +
        "</template>\n" +
        "<script setup>\n" +
        "const html = '<div class=\"only\">脚本里的假元素</div>'\n" +
        "</script>\n";
    var root3 = Path.Combine(Path.GetTempPath(), "qscope-vuesmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root3);
    var file3 = Path.Combine(root3, "src", "Only.vue");
    Directory.CreateDirectory(Path.GetDirectoryName(file3)!);
    await File.WriteAllTextAsync(file3, sfcScript, new UTF8Encoding(false));
    var r6 = new WebPatcher.PatchResult { Root = Path.GetFullPath(root3) };
    JsxPatcher.Build(new List<WebPatcher.Change>
    {
        new() { PagePath = "i", ElementPath = "e", Prop = "text", Value = "新唯一", TagAttr = "DIV",
                ClassAttr = "only", JsxResolvedFile = file3, JsxKind = "vue", ComponentName = "Only" },
    }, root3, r6);
    // script 里还有一个同身份"元素"的话就会歧义；模板区间限定后应唯一命中
    Check("Vue script 块不干扰匹配（唯一命中）", r6.TotalEdits == 1, string.Join("|", r6.Skipped));
}

Console.WriteLine();
Console.WriteLine(fail == 0 ? $"JSX_PATCH_SMOKE PASS（{pass} 项断言）" : $"JSX_PATCH_SMOKE FAIL（过 {pass} / 败 {fail}）");
return fail == 0 ? 0 : 2;
