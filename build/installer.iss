; QScope 安装包（Inno Setup 6）
; 用法：ISCC /DMyAppVersion=1.2.0 installer.iss
; 版本号单一来源是 csproj 的 <Version>（关于页从程序集读）；打包脚本会自动从
; csproj 提取并注入 /DMyAppVersion，这里不写死。
;
; 前置：先跑 start.bat publish（或 build_installer.ps1）产出 dist\QScope\
;（published host + agent 探针）。缺 agent\sitecustomize.py 时本文件会直接报错——
; 纯 dotnet publish 的输出 PyQt 模式是死的，不能让它静默出货。
;
; 向导语言：英文 Default.isl（Inno 自带）。简中翻译在 Unofficial 目录，本次构建
; 环境（GitHub 直连与镜像均失败）拉不到，回落英文；产品界面本身全中文不受影响。

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif

#define MyAppName "QScope"
#define MyAppExeName "QScope.exe"
#define MyAppPublisher "dudu"
#define MyAppId "{{7C1E9F62-4A8D-4B7E-9C30-QSCOPE0000001}"

; 硬规则：默认装 D 盘（存在才用），否则回落系统默认目录
#ifndef MyAppDir
  #if DirExists('D:\')
    #define MyAppDir "D:\QScope"
  #else
    #define MyAppDir "{autopf}\QScope"
  #endif
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={#MyAppDir}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=release
OutputBaseFilename=QScope_Setup_{#MyAppVersion}
SetupIconFile=..\host\QScope.Host\Assets\QScope.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}
; 升级时自动关掉正在运行的旧 QScope（目标机上的被测程序不受影响）
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
; dist\QScope = start.bat publish 的产物（host + agent 探针）
Source: "..\dist\QScope\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; 升级时清掉带版本号的旧快捷方式，避免桌面堆一排
Type: files; Name: "{autodesktop}\{#MyAppName} v*"
Type: files; Name: "{autoprograms}\{#MyAppName} v*"

[Icons]
Name: "{autodesktop}\{#MyAppName} v{#MyAppVersion}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autoprograms}\{#MyAppName} v{#MyAppVersion}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"

[Run]
; 装完拉起新版（静默升级也拉起）
Filename: "{app}\{#MyAppExeName}"; Description: "运行 {#MyAppName}"; Flags: nowait postinstall runasoriginaluser
