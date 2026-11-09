// ShellFrameworkSmoke：宿主内置框架（Electron / Tauri / WinUI 3 / MAUI / WinForms 兜底）的
// 识别断言。走 ShellFrameworks.Detect 纯逻辑，不起 GUI——demo 工程在 demos/ 下。
using QScope.Host.Services;

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine(ok ? $"  [+OK] {name}" : $"  [FAIL] {name}  {detail}");
    if (ok) pass++; else fail++;
}

// 仓库根按 QScope.sln 向上查找：硬编码 E:/工程源文件/... 换台机器必挂，
// 而且这个项目不在 sln 里，CI 也发现不了。
static string RepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QScope.sln"))) dir = dir.Parent;
    return dir?.FullName ?? throw new InvalidOperationException("找不到仓库根（QScope.sln）");
}

var root = Path.Combine(RepoRoot(), "demos");

// 1. Electron：package.json 识别 + main.js loadFile 入口解析
var e = ShellFrameworks.Detect(Path.Combine(root, "electron-app"));
Check("Electron 识别 kind=electron", e?.Kind == "electron", e?.Kind ?? "null");
Check("Electron 入口解析 index.html", e?.Entry == "index.html", e?.Entry ?? "null");

// 2. Tauri：src-tauri/tauri.conf.json 的 frontendDist → dist/index.html
var t = ShellFrameworks.Detect(Path.Combine(root, "tauri-app"));
Check("Tauri 识别 kind=tauri", t?.Kind == "tauri", t?.Kind ?? "null");
Check("Tauri 入口 dist/index.html", t?.Entry == "dist/index.html", t?.Entry ?? "null");

// 3. WinUI 3：UseWinUI + WindowsAppSDK
var w = ShellFrameworks.Detect(Path.Combine(root, "winui-app"));
Check("WinUI 3 识别 kind=winui", w?.Kind == "winui", w?.Kind ?? "null");

// 4. MAUI：UseMaui
var m = ShellFrameworks.Detect(Path.Combine(root, "maui-app"));
Check("MAUI 识别 kind=maui", m?.Kind == "maui", m?.Kind ?? "null");

// 5. WinForms 兜底识别（正式识别走 qscope.arch.winforms 包）
var f = ShellFrameworks.Detect(Path.Combine(root, "winforms-app"));
Check("WinForms 兜底识别 kind=winforms", f?.Kind == "winforms", f?.Kind ?? "null");

// 6. 非 shell 工程（静态网页 demo——PyQt fixtures 无 csproj/package.json）→ null
var n = ShellFrameworks.Detect(Path.Combine(RepoRoot(), "tests", "fixtures"));
Check("非 shell 工程 → null", n == null, n?.Kind ?? "null");

Console.WriteLine();
Console.WriteLine(fail == 0 ? $"SHELL_FRAMEWORK_SMOKE PASS（{pass} 项断言）" : $"SHELL_FRAMEWORK_SMOKE FAIL（过 {pass} / 败 {fail}）");
return fail == 0 ? 0 : 2;
