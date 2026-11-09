<#
.SYNOPSIS
  把一个功能包打成可安装的 .qs 文件（本质 zip：arch.json + 入口程序集 + 依赖）。

.DESCRIPTION
  只做本地打包，不碰 NAS / 远端清单。产出的 .qs 结构就是加载器要读的结构：
  根目录直接是 arch.json 与 QScope.Arch.*.dll，没有多余的一层文件夹。

.PARAMETER Arch
  html | pyqt

.PARAMETER Configuration
  默认 Release。

.PARAMETER OutDir
  相对仓库根的输出目录，默认 dist。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\pack-arch.ps1 -Arch html
#>
param(
    [ValidateSet("html", "pyqt", "android", "wpf", "winforms", "electron", "tauri", "winui", "maui")]
    [string]$Arch = "html",
    [string]$Configuration = "Release",
    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Split-Path -Parent $PSScriptRoot

$map = @{
    html = "plugins\QScope.Arch.Html\QScope.Arch.Html.csproj"
    pyqt = "plugins\QScope.Arch.PyQt\QScope.Arch.PyQt.csproj"
    android = "plugins\QScope.Arch.Android\QScope.Arch.Android.csproj"
    wpf = "plugins\QScope.Arch.Wpf\QScope.Arch.Wpf.csproj"
    winforms = "plugins\QScope.Arch.Winforms\QScope.Arch.Winforms.csproj"
    electron = "plugins\qscope.arch.electron\QScope.Arch.Electron.csproj"
    tauri = "plugins\qscope.arch.tauri\QScope.Arch.Tauri.csproj"
    winui = "plugins\qscope.arch.winui\QScope.Arch.WinUI3.csproj"
    maui = "plugins\qscope.arch.maui\QScope.Arch.NET_MAUI.csproj"
}
$proj = Join-Path $root $map[$Arch]
if (-not (Test-Path $proj)) { throw "找不到工程：$proj" }
$projDir = Split-Path -Parent $proj

# 1) 读清单：id / version / assembly 都以 arch.json 为准，脚本不另存一份
$manifestPath = Join-Path $projDir "arch.json"
if (-not (Test-Path $manifestPath)) { throw "缺少清单：$manifestPath" }
$manifest = [IO.File]::ReadAllText($manifestPath, [Text.Encoding]::UTF8) | ConvertFrom-Json

# 2) publish 到临时目录（不污染仓库）
$stage = Join-Path $env:TEMP ("qscope-pack\" + $manifest.id)
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
Write-Host "[pack] $($manifest.id) $($manifest.version) → 打包中…"

& dotnet publish $proj -c $Configuration -o $stage --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出码 $LASTEXITCODE）" }

# 清单不随构建复制（多包同名会撞发布路径），打包时从源码目录放进包根
Copy-Item (Join-Path $projDir "arch.json") (Join-Path $stage "arch.json") -Force
$mcpPath = Join-Path $projDir "mcp.json"
if (Test-Path $mcpPath) { Copy-Item $mcpPath (Join-Path $stage "mcp.json") -Force }

# 2.5) 主壳提供的依赖不进包：同一份契约被加载两次会导致类型身份不一致
foreach ($dep in $manifest.dependencies) {
    if ($dep.mode -ne "shell") { continue }
    $prefix = switch ($dep.id) {
        "qscope.sdk" { "QScope.Sdk" }
        default { $null }
    }
    if (-not $prefix) { continue }
    Get-ChildItem $stage -Filter ("$prefix.*") -File | Remove-Item -Force
}

# 2.5) WPF 包自带启动钩子与进程内探针（宿主发布目录不带这些）
if ($manifest.id -eq "qscope.arch.wpf") {
    $hookDir = Join-Path $stage "agent\hooks"
    New-Item -ItemType Directory -Path $hookDir -Force | Out-Null
    $hook = Join-Path $root "plugins\QScope.Arch.Wpf\Hook\bin\$Configuration\netstandard2.0\QScope.Arch.Wpf.Hook.dll"
    if (-not (Test-Path $hook)) { throw "WPF 钩子未构建：$hook" }
    Copy-Item $hook (Join-Path $hookDir "QScope.Arch.Wpf.Hook.dll") -Force

    $probeDir = Join-Path $stage "agent\probe"
    New-Item -ItemType Directory -Path $probeDir -Force | Out-Null
    $probe = Join-Path $root "plugins\QScope.Arch.Wpf\Probe\bin\$Configuration\net6.0-windows\QScope.Arch.Wpf.Probe.dll"
    if (-not (Test-Path $probe)) { throw "WPF 探针未构建：$probe" }
    Copy-Item $probe (Join-Path $probeDir "QScope.Arch.Wpf.Probe.dll") -Force
}

# 2.5) WinForms 包同样自带启动钩子与进程内探针
if ($manifest.id -eq "qscope.arch.winforms") {
    $hookDir = Join-Path $stage "agent\hooks"
    New-Item -ItemType Directory -Path $hookDir -Force | Out-Null
    $hook = Join-Path $root "plugins\QScope.Arch.Winforms\Hook\bin\$Configuration\netstandard2.0\QScope.Arch.Winforms.Hook.dll"
    if (-not (Test-Path $hook)) { throw "WinForms 钩子未构建：$hook" }
    Copy-Item $hook (Join-Path $hookDir "QScope.Arch.Winforms.Hook.dll") -Force

    $probeDir = Join-Path $stage "agent\probe"
    New-Item -ItemType Directory -Path $probeDir -Force | Out-Null
    $probe = Join-Path $root "plugins\QScope.Arch.Winforms\Probe\bin\$Configuration\net6.0-windows\QScope.Arch.Winforms.Probe.dll"
    if (-not (Test-Path $probe)) { throw "WinForms 探针未构建：$probe" }
    Copy-Item $probe (Join-Path $probeDir "QScope.Arch.Winforms.Probe.dll") -Force
}

# 2.5) PyQt 包自带 Python 探针（宿主发布目录不再携带 qscope_probe / sitecustomize）
if ($manifest.id -eq "qscope.arch.pyqt") {
    $agentStage = Join-Path $stage "agent"
    New-Item -ItemType Directory -Path $agentStage -Force | Out-Null
    Copy-Item (Join-Path $root "agent\sitecustomize.py") (Join-Path $agentStage "sitecustomize.py") -Force
    Copy-Item (Join-Path $root "agent\qscope_probe") (Join-Path $agentStage "qscope_probe") -Recurse -Force
    Get-ChildItem $agentStage -Directory -Recurse -Filter "__pycache__" | Remove-Item -Recurse -Force
}

# 3) 清单与产物必须对得上：入口程序集缺失说明 publish 出问题，不要产出坏包
$entry = Join-Path $stage $manifest.assembly
if (-not (Test-Path $entry)) { throw "清单里的入口程序集不存在：$($manifest.assembly)" }
if (-not (Test-Path (Join-Path $stage "arch.json"))) { throw "产物里没有 arch.json" }

# 3.5) 依赖完整性：deps.json 里声明的每个运行时文件，都必须真的在包里。
# 背景：类库项目默认 CopyLocalLockFileAssemblies=false，NuGet 运行时依赖不进 bin，
# 而打包只拷 bin。曾因此出现过"包里少一个纯托管依赖、运行到相关功能才静默失效"的问题；
# HTML 包的 System.Drawing.Common 也缺过，只是 WebView2 的 buildTransitive targets
# 顺手复制了别的文件，把这个洞盖住了一半。这条断言就是为了不再靠人眼发现。
#
# 判据用 deps.json 而不是"csproj 的包名 = dll 名"：WebView2 的包装配名是拆开的
# （Core / WinForms / Wpf），按包名找文件必然误报。deps.json 的 runtime 键才是实际清单，
# 且路径可能带 lib/net8.0/ 这类前缀，所以只按文件名（Leaf）比对。
$depsFile = Get-ChildItem $stage -Filter "*.deps.json" -File | Select-Object -First 1
if (-not $depsFile) { throw "产物里没有 deps.json，无法校验依赖完整性" }
$deps = Get-Content $depsFile.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
$targetName = @($deps.targets.PSObject.Properties.Name)[0]
$targetNode = $deps.targets.PSObject.Properties[$targetName].Value

$shellPrefixes = @()
foreach ($dep in $manifest.dependencies) {
    if ($dep.mode -eq "shell" -and $dep.id -eq "qscope.sdk") { $shellPrefixes += "QScope.Sdk" }
}

$missing = @()
foreach ($libProp in $targetNode.PSObject.Properties) {
    $skip = $false
    foreach ($pre in $shellPrefixes) { if ($libProp.Name -like "$pre/*") { $skip = $true } }
    if ($skip) { continue }
    $node = $libProp.Value
    $files = @()
    if ($node.runtime) { $files += $node.runtime.PSObject.Properties.Name }
    if ($node.runtimeTargets) { $files += $node.runtimeTargets.PSObject.Properties.Name }
    foreach ($f in $files) {
        $leaf = Split-Path $f -Leaf
        if (-not (Get-ChildItem $stage -Filter $leaf -File -Recurse -ErrorAction SilentlyContinue)) {
            $missing += ("{0} → {1}" -f $libProp.Name, $leaf)
        }
    }
}
if ($missing.Count -gt 0) {
    throw ("包缺少运行时依赖：`n  {0}`n检查对应包 csproj 是否有 CopyLocalLockFileAssemblies=true。" -f ($missing -join "`n  "))
}
Write-Host ("[pack] 依赖完整：{0} 个库的运行时文件都在包内" -f @($targetNode.PSObject.Properties).Count)

# 4) 包文件 + sha256（.qs 本质是 zip，文件名带版本，方便远端按版本比对）
$out = Join-Path $root $OutDir
if (-not (Test-Path $out)) { New-Item -ItemType Directory -Path $out | Out-Null }
$pkg = Join-Path $out ("{0}-{1}.qs" -f $manifest.id, $manifest.version)
# Compress-Archive 只认 .zip 后缀：先压成临时 zip 再改名，避免依赖第三方压缩库
$tmpZip = Join-Path $out ("{0}-{1}.zip" -f $manifest.id, $manifest.version)
if (Test-Path $pkg) { Remove-Item $pkg -Force }
if (Test-Path $tmpZip) { Remove-Item $tmpZip -Force }
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $tmpZip -CompressionLevel Optimal
Move-Item $tmpZip $pkg -Force

# 不再生成校验文件（发布流程按用户要求简化，只保留 .qs 本体）
foreach ($stale in @("$pkg.sha256", (Join-Path $out ("{0}-{1}.zip.sha256" -f $manifest.id, $manifest.version)))) {
    if (Test-Path $stale) { Remove-Item $stale -Force }
}

Write-Host "[pack] 完成：$pkg"
