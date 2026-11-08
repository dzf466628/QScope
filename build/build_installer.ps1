# QScope 安装包构建（Inno Setup 6）
# 用法：
#   powershell -File build\build_installer.ps1            # 用 VERSION 文件里的当前版本
#   powershell -File build\build_installer.ps1 -Version 1.2.1
#
# 流程：发布 host + agent 探针到 dist\QScope（start.bat publish 的等价物）→
# 从 VERSION 文件读版本号（唯一来源，csproj 也读它）→ ISCC 编译安装包 → 产物校验。
# 硬规则：任何缺件（dotnet / ISCC / agent 探针）直接失败并给出下一步，不静默。
param(
    [string]$Version = "",
    # 安装包不内置框架功能包（qscope.arch.*）：用户装好主程序后，
    # 在软件里（欢迎窗「还能下载」/ 工具 → 支持的架构 → 拉取）自行下载安装。
    # 设计库（qscope.design-md）不是框架，仍然随包发布。
    [switch]$NoFrameworks
)
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot   # 仓库根

# ---- 1) 版本号：唯一来源 = 仓库根 VERSION（csproj 也读这个文件）；-Version 可覆盖 ----
$versionFile = Join-Path $Root "VERSION"
if (-not $Version) {
    if (-not (Test-Path $versionFile)) { throw "找不到 VERSION 文件：$versionFile" }
    $Version = (Get-Content $versionFile -Raw).Trim()
    if ($Version -notmatch '^\d+\.\d+\.\d+$') {
        throw "VERSION 必须是纯数字 x.y.z（FileVersion 要四段，脚本会补 .0）：$Version"
    }
}
Write-Host "[QScope] 版本：$Version（来源 VERSION 文件）"

# ---- 2) dotnet ----
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) {
    foreach ($c in @("$env:ProgramFiles\dotnet\dotnet.exe", "${env:ProgramFiles(x86)}\dotnet\dotnet.exe")) {
        if (Test-Path $c) { $dotnet = $c; break }
    }
}
if (-not $dotnet) { throw "找不到 dotnet。请先安装 .NET 8 SDK：https://dotnet.microsoft.com/download/dotnet/8.0" }

# ---- 3) ISCC（Inno Setup 6）----
$iscc = $null
foreach ($c in @("$env:ProgramFiles\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")) {
    if (Test-Path $c) { $iscc = $c; break }
}
if (-not $iscc) { throw "找不到 ISCC.exe。请先安装 Inno Setup 6：https://jrsoftware.org/isdl.php（winget install JRSoftware.InnoSetup）" }

# ---- 4) 发布 host + agent 探针 ----
$Dist = Join-Path $Root "dist\QScope"
Write-Host "[QScope] 发布 host → $Dist"
# self-contained：安装包自带 .NET 8 运行时，目标机装完即用（不再要求预装 Desktop Runtime）。
# 代价是体积（安装包 ~80MB vs 依赖框架版 ~5MB）——按 dudu 规范"打包=完整的安装包"，选全。
& $dotnet publish (Join-Path $Root "host\QScope.Host\QScope.Host.csproj") -c Release -r win-x64 --self-contained true -o $Dist --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败。" }
# 先删后拷：Copy-Item -Recurse 在目标已存在时会把源**放进**目标（变成 agent\agent），
# 上一次打包的残留会让新文件（如 design-md、mcp_server.py）根本进不去发布目录。
$agentDest = Join-Path $Dist "agent"
if (Test-Path $agentDest) { Remove-Item $agentDest -Recurse -Force }
Copy-Item (Join-Path $Root "agent") $agentDest -Recurse -Force
# 探针随 PyQt 包发布：宿主的 agent\ 只留 MCP 服务端与设计库，不再带 qscope_probe
Remove-Item (Join-Path $agentDest "qscope_probe") -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $agentDest "sitecustomize.py") -Force -ErrorAction SilentlyContinue
# 不带字节码缓存出货：别的 Python 版本留下的陈旧 .pyc 会遮住 sitecustomize.py
Get-ChildItem $agentDest -Directory -Recurse -Filter "__pycache__" | Remove-Item -Recurse -Force
if (-not (Test-Path (Join-Path $Dist "agent\mcp_server.py"))) {
    throw "agent\mcp_server.py 没进发布目录，MCP 功能不可用，禁止出货。"
}
if (-not (Test-Path (Join-Path $Dist "plugins\qscope.arch.pyqt\agent\sitecustomize.py"))) {
    throw "PyQt 包没有带上 Python 探针（plugins\qscope.arch.pyqt\agent\sitecustomize.py 缺失）。"
}
# 设计库是可选资源包：放在 plugins\qscope.design-md\，宿主 agent\ 不再携带
$designSrc = Join-Path $agentDest "design-md"
if (Test-Path $designSrc) {
    $designDest = Join-Path $Dist "plugins\qscope.design-md\design-md"
    New-Item -ItemType Directory -Path $designDest -Force | Out-Null
    Copy-Item (Join-Path $designSrc "*") $designDest -Recurse -Force
    Remove-Item $designSrc -Recurse -Force
}
if (-not (Test-Path (Join-Path $Dist "plugins\qscope.design-md\design-md\index.json"))) {
    throw "设计库没有进发布目录（plugins\qscope.design-md\design-md\index.json 缺失）。"
}
# VERSION 必须进发布目录：mcp_server.py 靠它报版本，缺失会退化成 0.0.0-dev
Copy-Item (Join-Path $Root "VERSION") (Join-Path $Dist "VERSION") -Force
if (-not (Test-Path (Join-Path $Dist "VERSION"))) { throw "VERSION 没拷进发布目录。" }

# ---- 4.5) 框架功能包不进安装包（-NoFrameworks）----
# 发布与校验都按完整流程走完（保证源没问题），ISCC 之前才移除——
# 这样「缺件失败」的保护一条不少，只是最后不打进包。
if ($NoFrameworks) {
    $pluginsDir = Join-Path $Dist "plugins"
    if (Test-Path $pluginsDir) {
        $frameworkPacks = Get-ChildItem $pluginsDir -Directory |
            Where-Object { $_.Name -like "qscope.arch.*" }
        foreach ($p in $frameworkPacks) {
            Remove-Item $p.FullName -Recurse -Force
            Write-Host "[QScope] 已移除框架包（-NoFrameworks）：$($p.Name)"
        }
        Write-Host "[QScope] 框架由用户在软件内下载安装（NAS packs）。"
    }
}

# ---- 5) ISCC 编译安装包 ----
Write-Host "[QScope] 编译安装包（Inno Setup）…"
& $iscc "/DMyAppVersion=$Version" (Join-Path $Root "build\installer.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败。" }

# ---- 6) 产物校验 ----
$exe = Join-Path $Root "build\release\QScope_Setup_$Version.exe"
if (-not (Test-Path $exe)) { throw "安装包没生成：$exe" }
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host ""
Write-Host "[QScope] 安装包就绪：$exe（$size MB）"
Write-Host "[QScope] 默认安装到 D:\QScope（D 盘不存在时回落系统默认目录）。"
