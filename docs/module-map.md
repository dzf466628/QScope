# QScope 分块说明

> 目的：下一次优化时，先在这里定位"该改哪一块"，而不是从 4000 行的主窗口里翻。
> 最后更新：2026-11-09（契约 v9，九个功能包：PyQt / HTML / WPF / Android / WinForms
> + Electron / Tauri / WinUI 3 / .NET MAUI）

## 0. 依赖规则（违反这三条就会退回"包和壳绑死"）

1. **主壳只依赖 SDK**，编译期不得引用任何 `QScope.Arch.*` 类型或类型名字符串。
2. **功能包只依赖 SDK**，不得引用主壳程序集；需要壳的能力时走 `IHostServices`。
3. **SDK 不放业务逻辑**：只放契约、共享模型、纯算法（视口、解释器定位、弹窗外壳）。

验证手段：`grep -rn "QScope.Arch" host --include=*.cs` 应为空；`publish` 根目录不得出现 `QScope.Arch.*.dll`。

## 1. 模块表

| 块 | 位置 | 职责 | 不该放在这里 |
|---|---|---|---|
| 主壳 | `host/QScope.Host` | 窗口/菜单/树/属性/历史/工程库/MCP；四种模式的**呈现** | 架构专属的设备交互、CDP、adb、Python 探针细节、启动钩子 |
| SDK | `sdk/QScope.Sdk` | 契约、共享模型、纯算法、弹窗外壳 | 具体架构判断、文件系统副作用（安装器除外，它属于壳） |
| PyQt 包 | `plugins/QScope.Arch.PyQt` | 探针进程、收树协议、残留清理 | 树渲染、属性面板、保存流程 |
| HTML 包 | `plugins/QScope.Arch.Html` | WebView2/CDP、DOM 树、样式回写、补丁与撤销 | 右侧列布局、树控件 |
| Android 包 | `plugins/QScope.Arch.Android` | adb、uiautomator、布局索引、XML 回写、构建安装、两个对话框 | 主窗口树/属性/截图标注的呈现 |
| WPF 包 | `plugins/QScope.Arch.Wpf` | 启动钩子（`netstandard2.0`）、进程内探针（`net6.0-windows`）、XAML 回写、构建与启动、改动历史 | 树渲染、属性面板、保存流程 |
| WinForms 包 | `plugins/QScope.Arch.Winforms` | 启动钩子、进程内 Control 树、实时改、Designer.cs 回写、改动历史 | 树渲染、属性面板、保存流程 |
| Electron / Tauri 包 | `plugins/qscope.arch.electron` / `.tauri` | 工程识别 + 入口解析（渲染层复用 HTML 包） | 浏览器与回写（在 HTML 包） |
| WinUI 3 / MAUI 包 | `plugins/qscope.arch.winui` / `.maui` | 工程识别 + 进程外 UIA 探测（`QScope.Arch.Uia`：读树、改文本/勾选/滑块；无源码回写） | 属性面板样式段（颜色/圆角 UIA 读不到，面板隐藏） |
| 构建 | `build/` | 包整理（`ArchPacks.targets`）、打包（`pack-arch.ps1`）、安装器脚本 | 运行时代码 |
| 测试 | `tests/` | 四套烟测 + Python 回归 + 夹具 | 生产逻辑 |

## 2. 主壳内部分块

| 文件 | 负责 | 与包的边界 |
|---|---|---|
| `MainWindow.xaml(.cs)` | 布局、模式切换、打开工程、缩略图、MCP 路由。列宽规则：无浏览器/模拟器时属性列固定 360（可拖到 420 上限），树列吃剩余；浏览器/安卓模式树列固定、属性与画面按比例 | 只调 `IProbeSession` / `IWebModeController` / `IAndroidWorkspace` |
| `MainWindow.AndroidWorkspace.cs` | 安卓**呈现**：树同步、截图、标注、触摸拾取回调 | 设备交互全部走 `_android`（门面） |
| `MainWindow.Props.cs` | 属性面板；四种模式的分支 | 网页走 `_web`，安卓走 `_android`，PyQt / WPF 用本地树（`_selected`，WPF 另有「WPF 样式」组：内边距/边框/阴影） |
| `MainWindow.Mcp.cs` | MCP 工具分发 | 安卓快照走 `_android.WriteMcpTree` |
| `Services/ArchitectureRegistry.cs` | 扫描、加载、能力查找、缺包原因 | 唯一知道"包在哪"的地方 |
| `Services/ArchitectureInstaller.cs` | .qs 安装 / 卸载；卸载写 `.uninstalled-<id>` 墓碑，防构建重新拷包后复活 | 不加载程序集，只做文件与清单校验 |
| `Services/Offline*.cs` | 包缺失时的空实现 | 保证壳不空引用，且能给出原因 |
| `Views/ArchitecturesDialog.cs` | 两列卡片式包管理：远端检查、安装/更新、卸载 | 只读注册表、PackUpdates 与安装器 |
| `Views/ColorPickerDialog.cs` + `ColorGradientControls.cs` + `ScreenColorPicker.cs` | 取色器：SV 色盘/色相条/Hex/40 色相色板/我的颜色/屏幕吸管。色板与交互移植自 dudu-craft `code/app/color_picker.py`；吸管用 GDI BitBlt + WH_MOUSE_LL，不引 System.Drawing | 不参与探测协议；吸管钩子必须在关闭/取消/异常路径全部卸载 |
| `Views/ColorPalette.cs` + `Services/ColorUtil.cs` | 色板数据与 `%APPDATA%/QScope/colors.json`（最多 20，原子写）；颜色解析/归一化统一入口 | 不写工程目录、不影响探针颜色格式（统一大写 #RRGGBB） |

## 3. 关键流程（改之前先看这里）

**① 启动**：`MainWindow` 构造 → `ArchitectureRegistry.Default` 扫 `plugins/*/arch.json`
→ 按能力接口创建 `IProbeSession` / `IWebModeController` / `IAndroidWorkspace`，失败则用 `Offline*`。
> WPF 复用 `IProbeSession` 这条路（`IProbeEngineProvider.CreateProbeSession()`），
> 只是 `RequiresPythonRuntime = false`——主壳据此隐藏解释器栏，"解释器"对进程内探针无意义。
> 引擎是**窗口级常驻**，装/卸包必须重启才生效。

**② 打开工程**：`OpenProjectRecord` 先查缺包（三种 kind 都拦）→ 切模式 → 恢复该工程的 UI 状态
→ 网页 `OpenProjectAsync` / 安卓 `OpenAndroidWorkspace` / PyQt 等用户点「启动注入」。
> 多工程隔离靠 `_projectGeneration` 与每工程自己的 `ProjectRecord`（入口/解释器/数据目录/展开状态）。

**③ 安装包**：卡片「安装/更新」→ 下载 `.qs` → `ArchitectureInstaller.Install`（本质 zip）→ 解析清单 → 逐条校验条目路径 → 解到 `.staging-*`
→ `ReadPackage` 全量校验 → 替换目标目录（失败回滚）→ `Reload()` → 提示重启。

**④ 安卓改属性**：属性面板 → `_android.ShowPropsDialog`（包内）→ 写 XML + 可选构建安装
→ 壳立即 `BuildIndex`（增量缓存只重解析改过的文件），避免旧行号写错位置
→ 自动重抓一次（带当前节点 id 保留选中），树、截图、标注一起更新。

**⑤ 网页改样式**：属性面板 → `_web.PasteStyleAsync` / 控制器内部 CDP → 内存补丁栈
→ 保存时 `WebPatcher` 回写源码，撤销按补丁回滚。

## 4. 改动指南

| 要改什么 | 动哪里 | 同步项 |
|---|---|---|
| 契约签名 | `sdk/QScope.Sdk/Contracts/*` | `ArchitectureApi.Version++`、四个 `arch.json`、UiSmoke 的「接口 vN」 |
| 新增架构（复用现有引擎） | 新建 `plugins/<id>/`：清单 + `IProjectProbe` + 能力接口 | `ArchPacks.targets`、`pack-arch.ps1` 的 map/ValidateSet、HostSmoke 注册表断言 |
| 新增交互模式 | SDK 定义引擎接口 + 主壳加驱动 | 同上，另加 `Offline*` 降级与缺包提示 |
| 安卓设备交互 | `plugins/QScope.Arch.Android` | `IAndroidWorkspace`；宿主呈现保持不动 |
| 安卓呈现（树/截图/标注） | `MainWindow.AndroidWorkspace.cs` | 不碰包 |
| 网页 DOM/回写 | `plugins/QScope.Arch.Html` | 注入脚本在 `inject/`，改完跑 WebSmoke |
| 安装/卸载策略 | `ArchitectureInstaller` + `ArchitecturesDialog` | HostSmoke 的 installer 用例 |

## 5. 已知边界与待办（下次优化的入口）

| 项 | 现状 | 准备条件 |
|---|---|---|
| 远端功能包 | 已做：解析 `packs/` 目录页 + 逐包安装/更新；**不校验哈希**（用户要求） | 要更强校验再加清单/签名 |
| MCP 快照增量 | 每次全量写（单文件原子写，不会累积旧文件） | 需要节点 diff 协议 |
| Python 并行偶发失败 | `test_writeback_adversarial` 偶发，单独跑必过 | 需要抓并行时的临时目录冲突证据 |
| 安装包签名 | **用户明确暂不需要证书与哈希** | 暂不做 |

## 6. 检查基线（2026-11-08 四框架实测）

```bat
dotnet build QScope.sln -c Debug -warnaserror      :: 0 警告 0 错误
tests\UiSmoke\bin\Debug\net8.0-windows\UiSmoke.exe  :: 140 项全过
QSCOPE_TEST_PYTHON=<python> tests\HostSmoke\...\HostSmoke.exe tests\fixtures\pyqt_demo  :: PASS（353 条 OK）
tests\WebSmoke\bin\Debug\net8.0-windows\WebSmoke.exe  :: PASS（210 项）
tests\ViewportSmoke\bin\Debug\net8.0-windows\ViewportSmoke.exe  :: PASS
tests\WebAcceptance\bin\Debug\net8.0-windows\WebAcceptance.exe demo-web  :: PASS（节点 46 / 可定位 46）
tests\WpfSmoke\bin\Debug\net8.0-windows\WpfSmoke.exe  :: PASS（79 项）
tests\WpfHostSmoke\bin\Debug\net8.0-windows\WpfHostSmoke.exe  :: PASS（35 项）
python tests\e2e_injection.py                      :: PASS
python tests\smoke_windows.py                      :: PASS
python tests\acceptance_pyqt_project.py tests\fixtures\pyqt_demo  :: 33/33 PASS（连跑两次稳定）
python tests\run_all.py                            :: TOTAL=28 FAILED=0（14.1s）
```

> **安卓真机链路本次未验证**：本机没有 adb（PATH / ANDROID_HOME / `C:\Android\Sdk` 全无），
> 也没有连接设备。已覆盖的是 HostSmoke 里的纯逻辑用例（android / android-ui / android-tree /
> android-xml / android-index / android-input / android-build / android-file）——它们验证的是
> 命令构造、dump 解析、XML 回写、索引与构建调用，**不验证真机行为**。
> 要完整验收安卓，需要一台开了调试的设备 + adb。
>
> WPF 两个入口 2026-11-08 才加进 `QScope.sln`，此前只能手工 `dotnet run`。
> 加进去后 `dotnet build -warnaserror` 立刻报出 **9 个被长期掩盖的编译错误**
> （WpfHostSmoke 7 处 `CS8632`：项目是 `Nullable=disable` 却写了 `string?`；
> WpfSmoke 2 处 `CS8602`：`Task.Wait` 返回 true 后直接解引用 `.Result`）。已全部修掉。
> 教训：**没进解决方案的项目 = 没进警告闸门**。

注意：HostSmoke / WebSmoke / UiSmoke / WpfSmoke / WpfHostSmoke **不能并行**，会互相拖到超时；必须串行。

## 7. MCP 与功能包的关系

MCP 服务端是独立的 Python 进程（`agent/mcp_server.py`，stdio），**不在主壳里**：

- 数据方向：主壳写快照文件（`%TEMP%\qscope-mcp\*.json`），服务端只读；
  写回类工具走命令文件 + 会话令牌，主壳 1 秒一轮取走执行。
- 工具表在服务端（`TOOLS` / `HANDLERS`），**以前是写死的，装没装包都一样**。
- 现在按已安装包裁剪：服务端扫 `plugins/*/arch.json`（与主壳同一份清单），
  `TOOL_REQUIRES` 登记"哪个工具依赖哪个包"。安卓包不在时，`android_grab` /
  `get_android_tree` 不出现在 `tools/list`，直接调用返回"未安装"的人话错误。
  测试/便携布局可用 `QSCOPE_PLUGINS_DIR` 指定插件目录。
- **包已能自带 MCP 工具**（v7 起）：
  1. 包根放 `mcp.json`（工具名 / 描述 / inputSchema），服务端合并进 `tools/list`；
  2. SDK 的 `IMcpCommandHandler`（`CanHandle` / `Handle(argsJson)`）由包实现；
  3. 服务端把调用写进命令通道，主壳 `switch` 的默认分支转给
     `ArchitectureRegistry.HandleMcpTool`，再分发给认领该工具名的包。
  参考实现：`plugins/QScope.Arch.Android` 的 `android_tap`（按 id 或坐标点击）。
  约束：`Handle` 同步返回给 AI 的文本；抛异常会被转成"执行失败：…"。



## 8. 三遍检查记录（2026-11-07）

| 轮次 | 构建 | UiSmoke | HostSmoke | WebSmoke | Python |
|---|---|---|---|---|---|
| 第 1 遍 | 0/0 | 120/120 | PASS | PASS | 26/26 |
| 第 2 遍 | 0/0 | 120/120 | PASS | PASS | 26/26 |
| 第 3 遍 | 0/0 | 120/120 | PASS | PASS | **25/26（writeback 偶发 1 项失败）** |

第 3 遍的 `test_writeback_adversarial.py` 失败未能复现：随后连续 8 次单跑 + 3 次「WebSmoke 后紧接全量」均通过。
脚本本身在异常时会打印完整 traceback（`traceback.print_exc()`），下次复现可直接看栈。
**结论**：暂按环境性偶发处理，不掩盖、不结案；出现在并行（4 路）时，单独跑必过。

