# WPF 架构包实施计划（v1）

> 状态：计划待评审，未开工。目标是把 WPF（.NET 8）做成和 PyQt 同级的「读树 → 指哪改哪 → 回写」架构包。
> 开发纪律见 `docs/architecture-extension-points.md` 第五节：fixture 先行、隔离红线、模拟器优先。

## 一、目标与非目标

> 已拍板：.NET 6+ 尽量都支持；契约 v9 接受；**拾取是 V1 必做项**；名称类字段只读、不参与编辑/回写。

### v1 目标（可验收）

1. 识别 WPF 工程（含 `<UseWPF>true</UseWPF>` 的 csproj），进入与 PyQt 相同的工程态界面。
2. 注入目标进程，读到**真实运行中的**可视化树（窗口 + 控件 + 常用状态字段）。
3. 属性面板可改常用属性，**改完目标程序立即变**（依赖属性热改）。
4. 把改动回写到 XAML 源码，带确认 diff；支持撤销。
5. 右侧列显示目标窗口缩略图（模拟器优先：直接跑 fixture 本体）。
6. 卸载包后主壳照常启动，WPF 工程入口隐藏/降级，不影响 PyQt / HTML / Android。

### v1 非目标（明确不做）

- .NET Framework 4.x 工程（启动钩子机制不适用）。
- single-file / NativeAOT 发布的程序（`DOTNET_STARTUP_HOOKS` 不执行）。
- 模板（ControlTemplate/DataTemplate）内部元素的回写——只读展示，面板标注「模板内元素，不可回写」。
- 完整热重载（等同于 VS XAML Hot Reload）——v1 只做属性级 SetValue。
- 运行时拾取 overlay 不能省：V1 必须交付（M1-M4 全做完才算 V1）。

## 二、技术路线（Qt 五机制 → .NET 对应）

| Qt 机制 | WPF v1 方案 | 风险 |
|---|---|---|
| `sitecustomize` 注入 | **`DOTNET_STARTUP_HOOKS`**：会话启动目标时设置环境变量指向包内 `agent\hooks\QScope.Arch.Wpf.Hook.dll`，目标运行时在 Main 前加载钩子 | 仅 .NET 6+；single-file/AOT 不执行 |
| patch 构造函数抓诞生栈 | **v1 不做**。回写锚点用 `x:Name` / `AutomationProperties.AutomationId` + 树路径回退 | 无名元素回写靠启发式，必须确认 diff |
| 探针常驻 + 协议 | 复用宿主现有长度帧/stdout 令牌 + `%TEMP%\QSCOPE_*.json` 协议；钩子内启动 `WpfProbeRuntime`（Dispatcher 就绪后枚举、命令队列、事件上报） | 协议解析逻辑需在包内实现一份（后续可抽到 SDK） |
| setattr 热改 | Dispatcher 线程内 `DependencyObject.SetValue(dp, converted)`；属性白名单 + TypeConverter 反向转换 | 绑定属性会被本地值覆盖，必须提示 |
| 源码回写 | **XAML 文本补丁器**（保留格式）：按 `x:Name` 定位元素起始标签，插入/替换属性；无名元素按「父路径 + 同类型第 n 个」回退 | XML 实体/属性换行/样式引用等边界多 |

### 2.1 启动与注入细节

- 启动方式：优先直接运行已构建的 exe（`bin\<Config>\net8.0-windows\<Assembly>.exe`）；不存在时先 `dotnet build`（日志可见），仍失败则报错并提示手动构建。
- 工作目录 = 工程根；环境变量：
  - `DOTNET_STARTUP_HOOKS=<pack>\agent\hooks\QScope.Arch.Wpf.Hook.dll`
  - `QSCOPE_AGENT=1` / `QSCOPE_SESSION=<sid>` / `QSCOPE_WORKDIR=<project>` / `QSCOPE_DATA_DIR=<数据目录>`（完整复用现有变量名）
- 钩子职责（极薄）：
  1. 只在 `QSCOPE_AGENT=1` 时激活；
  2. 用 `AssemblyLoadContext.Default.Resolving` 从钩子所在目录加载依赖（钩子与探针同目录，避免目标 deps.json 找不到）；
  3. 反射加载 `QScope.Arch.Wpf.Probe.dll` 并调用 `Install()`，再交给 `Dispatcher.BeginInvoke` 等待 `Application.Current` 就绪。
- **版本策略（已拍板：尽量都用）**：钩子编 `netstandard2.0`（任何运行时都能加载），探针编 `net6.0-windows`——
  net6 程序集可运行在 .NET 6/7/8/9 上，一套二进制覆盖主流版本。检测 `runtimeconfig.json`：
  .NET Framework 4.x 明确报“不支持”，single-file/AOT 明确报“启动钩子不可用”。

### 2.2 树与属性映射

- 树：`Application.Current.Windows` 为根 → `VisualTreeHelper.GetChildrenCount/GetChild` 递归（跳过 `PopupRoot` 内部？按可见性过滤规则与 PyQt 对齐）；同时维护 LogicalTree 路径用于回写。
- 节点字段（`UiNode`）：
  - `Id`：由窗口 id + 树路径哈希得到，稳定跨刷新；
  - `Cls`：类型名（`Button`/`TextBlock`…）；`ObjectName`：`x:Name`（`FrameworkElement.Name`）；
  - `Name`：`AutomationProperties.Name` → `TextBlock.Text` → `ContentControl.Content as string` → `HeaderedContentControl.Header as string`；
  - **名称只读**：`x:Name` / `AutomationProperties.Name` 只用于展示与回写锚点，属性面板不提供编辑，
    回写也绝不改 `x:Name`——控件名不是用户可设置的外观属性，改名没有意义；
  - `X/Y/W/H/ScreenX/ScreenY`：`TransformToAncestor(window)` + `PointToScreen`；
  - `Visible/Enabled`：`IsVisible`/`IsEnabled`；`ToolTip`；文本框取 `Text`/`PasswordBox` 标记 masked；
  - `IsWindow/WindowTitle/Modal/WindowKind`：窗口根节点。
- 属性面板：复用宿主基于 `UiNode` + `ElementProfile` 的渲染；WPF 探针负责把 DP 集合映射到宿主已有的键位（`text`/`color`/`fontSize`/`width`/`height`/`margin`/`padding`/`visible`/`enabled`/`toolTip`…），未实现的键**返回 null 不显示**，不做假值。
- 命令集（与 PyQt 对齐）：`TREE`、`SET:`、`SETMANY:`、`PATCH_ALL`、`APPLY`、`UNDO`、`PICK_ON/PICK_OFF`、`CLEAR`、`THUMB:`、`SHOT:`。v1 必须先实现 `TREE/SET/SETMANY/THUMB`，其余按里程碑补。

### 2.3 热改与回写

- 白名单（v1）：`Width/Height/MinWidth/MaxWidth/Margin/Padding/Background/Foreground/FontSize/FontWeight/FontFamily/Text/Content/Visibility/IsEnabled/ToolTip/Opacity/CornerRadius`（按控件支持情况）。
- 值转换：`TypeDescriptor.GetConverter(dp.PropertyType)`；`Brush` 用 `BrushConverter`；`Thickness` 用 `ThicknessConverter`；失败则拒绝并回报原因。
- 绑定冲突：若 `BindingOperations.GetBindingExpression(...) != null`，改动前提示“该属性由绑定驱动，热改只覆盖当前值，重启后恢复”。（也可加“跳过绑定属性”的开关，默认允许。）
- 回写（v1）：
  - 只处理**直接写在 XAML 里的元素**；锚点 `x:Name` 精确匹配，未命名按父级路径 + 同类型序号匹配，置信度低时必须弹确认 diff；
  - 用文本补丁（定位 `<Type ...>` 起始标签，修改/插入属性），保留注释和排版；不支持“属性元素语法”的自动改写（遇到则拒绝并提示手动改）；
  - 补丁前备份到 `%APPDATA%\QScope\projects\<hash>\backups\`，复用现有历史/撤销基础设施。

## 三、契约与主壳改动（v9）

现状两处硬耦合必须改，否则包做出来也跑不起来：

1. `IProbeSession.Start(string agentDir, string pythonExe, string workdir, string entry, ...)` —— Python 专用签名。
2. 主壳“非 web 一律按 PyQt”：Python 校验、默认入口 `main.py`、模式标签“PyQt 工程模式”、错误提示“PyQt 功能包未加载”。

### 改动清单

| 位置 | 改动 | 兼容策略 |
|---|---|---|
| SDK `IProbeSession` | 新增 `ProbeLaunchContext(WorkDir, Entry, AgentDir, RuntimePath, DataDir, LastPid, LastStartTime)` + `bool Start(ProbeLaunchContext ctx)`（默认实现转调旧签名） | 旧包不改也能加载；`ArchitectureApi.Version` 升 9 |
| SDK `IProbeEngineProvider` | 新增 `bool RequiresPythonRuntime => true;`（默认实现） | 同上 |
| 主壳 | Python 校验/解释器栏/「更改」按钮按 capability 决定；WPF 显示“运行时：.NET 8” | PyQt 行为不变 |
| 主壳 | 默认入口按 kind：pyqt→`main.py`；wpf→自动找 exe/csproj；找不到时报明确错误 | 仅新增分支 |
| 主壳 | 模式标签与日志按 kind 显示“WPF 工程模式”；`_mode` 仍用 `pyqt` 语义分支（新增 `IsProbeMode`） | 避免大范围改 `_mode` 字符串 |
| 三个既有包 | `arch.json` 的 `apiVersion` 同步 9，重打包 | 旧 1.0.2 包需随新主壳更新 |
| UiSmoke | 断言“支持的架构”与模式标签时覆盖 WPF 卡片 | 不改旧断言语义 |

> 备选：不做 v9，让 WPF 包复用 `Start(... pythonExe ...)` 并把 exe 塞进 `pythonExe` 参数——能省契约改动，但语义污染、错误提示与 UI 都得打补丁，**不建议**。

## 四、包结构

```
plugins/QScope.Arch.Wpf/
  arch.json                       kind: wpf, badge: WPF, priority: 20（PyQt 40 > WPF 20 > Android 10）
  QScope.Arch.Wpf.dll             描述符 + 分型器 + WpfProbeSession（进程启动/协议/清理）
  agent/
    hooks/QScope.Arch.Wpf.Hook.dll       启动钩子（极薄，仅解析依赖 + 调 Install）
    probe/QScope.Arch.Wpf.Probe.dll      进程内探针（树/属性/热改/截图/回写定位）
    probe/QScope.Arch.Wpf.Probe.deps.json
  mcp.json                        （可选）v1 不扩 MCP 面，先不放
```

- 包引用：Harmony **v1 不加**（不做诞生栈）；如后续要精确行号再加。
- 打包：`pack-arch.ps1` 的 `$map` 加 `wpf`；`ArchPacks.targets` 增加该包的 `agent` 目录复制分支（与 PyQt 同机制）。
- 依赖：WPF 程序集由目标进程提供（包内不复制 `PresentationFramework` 等）；探针只引用 BCL + WPF 引用程序集，编译 `net8.0-windows`。

## 五、Fixture 设计（`tests/fixtures/wpf_demo`）

最小 .NET 8 WPF 应用（无第三方依赖），覆盖纪律要求的样本：

| 控件 | 目的 |
|---|---|
| `Window` 主窗口 + 一个 `Grid`/`StackPanel` 嵌套 | 树层级与布局 |
| 命名 `Button x:Name="BtnPrimary"` | 回写精确锚点 |
| 未命名 `Button`（与上面同父同类型） | 回写回退路径（序号匹配） |
| `TextBlock x:Name="TxtTitle"` | 文本属性 + 回写 |
| `TextBox` / `PasswordBox` | 值/掩码/禁用态 |
| `CheckBox` | checked 状态 |
| `ListBox` + 3 项 | 子项树 |
| 绑定样本（`Text="{Binding Title}"`） | 验证“热改覆盖绑定”的提示 |
| `UserControl` 内一个 `Button` | 验证“模板/子控件内元素不可回写”的拒绝路径 |

验收：能通过 `dotnet build` 构建；exe 路径可预测；启动后 3 秒内出树。

## 5.5 M1 注入验证结果（2026-11-07 实测）

- `DOTNET_STARTUP_HOOKS` 在 fixture（.NET 8.0.31）上验证通过：钩子先于 Main 执行，
  日志 `QSCOPE_hook_<sid>.log` 记录 pid/runtime/base；钩子用 `Assembly.LoadFrom` 成功加载
  net6.0-windows 探针（net6 程序集在 net8 运行时上可用，验证了「一套二进制覆盖 6/7/8/9」）。
- **视觉树必须过滤模板**：原始 79 节点里大半是 Button/Window 模板内部的 Border/ContentPresenter/
  templateRoot。规则：`TemplatedParent != null` 的元素**不建节点、但透传其子元素**
  （整棵跳过会把窗口内容一起丢掉）。加上 TextBoxView/AdornerLayer 等基础设施黑名单后，
  fixture 树收敛为 20 个节点，正好是用户 XAML 里写的控件。
- 结论：M1 的「注入 + 读树」链路可行，下一步接协议（TREE/J 文件）与 WpfSmoke。

## 5.6 M1 完成情况（2026-11-07）

| 交付 | 结果 |
|---|---|
| `plugins/QScope.Arch.Wpf/` | `arch.json`（kind `wpf` / badge `WPF` / priority 20）+ 描述符 + 分型器 + `WpfProbeSession` |
| 会话启动 | 解析 csproj → 找 exe（缺失则 `dotnet build`）→ 挂 `DOTNET_STARTUP_HOOKS` 启动 → 读树 JSON → 抛 `OnTree` |
| 命令通道 | `TREE`：宿主写 `%TEMP%\QSCOPE_wpf_cmd_<sid>.txt`，探针 200ms 轮询后重写快照 |
| 退场 | `Stop()` 杀进程树、删命令文件；`LaunchedPid` 交给宿主做下次精确清理 |
| 构建暂存 | `ArchPacks.targets`（Build/Publish 两段）+ 宿主 ProjectReference（Private=false） |
| 打包 | `pack-arch.ps1 -Arch wpf`：`.qs` 仅 **31KB**（钩子 + 探针 + 包 dll + 清单） |
| 测试 | `tests/WpfSmoke` 14 项全过；HostSmoke 增加 WPF 注册/分型断言；UiSmoke 120 不受影响 |

M1 收官，下一步 M2（属性面板 + DP 热改 + 撤销）。

## 5.7 M2 属性热改（2026-11-07 已完成）

| 能力 | 实现 |
|---|---|
| 协议 | 宿主 `SET:<id 去首字符>:<prop>:<value>` / `UNSET:<id>:<prop>`；会话还原 id（`w` 前缀）后写成 `SET\|id\|prop\|value` 交给探针 |
| 热改白名单 | text / windowTitle / toolTip / opacity / visible / enabled / fontSize / fontFamily / bold / italic / underline / value / width·height·min/max |
| 撤销 | 宿主 `UNSET` 还原该属性第一次改动前的值；探针另有 `UNDO` 栈（本地测试用） |
| 面板 | Role 映射（Label/Input/Button/CheckBox/…）+ FontInfo 上报，ElementProfile 能算出「文字」「字体」段（WpfSmoke 断言） |
| 命令去重 | 命令文件带 `#序号`：重复的 TREE / UNDO 不会被探针当成同一条忽略 |
| 测试 | WpfSmoke **22 项**：文本/字号热改、UNDO×2、未命名控件 SET、UNSET 还原、面板段落、二次 TREE |

已知限制（M3 处理）：绑定属性被本地值覆盖暂无 UI 提示（只写探针日志）；不支持属性会拒绝并留日志；模板内元素仍不可改。

## 5.8 M3 XAML 回写（2026-11-07 已完成 v1）

| 能力 | 实现 |
|---|---|
| 变更记录 | 探针把未写回改动落到 `%TEMP%\QSCOPE_wpf_diff_<sid>.json`（id / prop / 原值 / 新值）；UNSET 会移除，CLEAR 清空 |
| 补丁生成 | `PATCH_ALL`：会话读 diff → 按 `x:Name` 定位 XAML 元素 → 文本级替换/插入属性 → `SourcePatch.MultiFiles` |
| 定位策略 | 只支持**直接写在 XAML 里的命名元素**；未命名控件、模板/子控件内元素记为 `Skipped` 并说明原因 |
| 写回 | `APPLY`：按偏移倒序替换（保留原排版），写前备份到 `数据目录\backups\xaml\`，完成后清空 diff |
| 属性映射 | text→Text/Content/Title/Password、fontSize、fontFamily、bold→FontWeight、italic→FontStyle、underline→TextDecorations、toolTip、opacity、visible→Visibility、enabled→IsEnabled、value、宽高与最小最大 |
| 测试 | WpfSmoke **32 项**：补丁事件/文件归属/新值/未命名跳过/PATCH_ALL 日志/APPLY_OK/文件内容/备份存在 |

已知限制：①未命名元素 v1 不回写（符合“名字不是用户设置项”的约定，但会降低命中率，M3.1 可加树路径回退）；②XAML 里没有对应属性时采用“插入属性”，不处理属性元素语法（`<Button.Content>`）；③绑定属性会被本地值覆盖，UI 提示待补。

## 5.9 M4 缩略图与拾取（2026-11-07 已完成）

| 能力 | 实现 |
|---|---|
| 缩略图 | 会话 `CaptureThumbnailAsync` → 命令 `THUMB\|path` → 探针 `RenderTargetBitmap` 渲染活动窗口 → PNG 落盘（约 600×480，实测 >2KB） |
| 拾取（真实鼠标） | `PICK_ON` 时注册 `UIElement.PreviewMouseLeftButtonDownEvent` 类处理器；命中元素向上找节点 → 写 `QSCOPE_wpf_pick_<sid>.json` → 会话轮询转 `OnClick`；命中期间吞掉点击，避免误触业务按钮 |
| 拾取（自动化/坐标） | `PICKAT\|x\|y`：屏幕坐标 → `PointFromScreen` + `HitTest`，与鼠标路径共用 `EmitPick`，WpfSmoke 用它做回归 |
| 高亮 | 拾取后给目标元素加 `Adorner`（2px 品牌红描边），`PICK_OFF`/`CLEAR` 移除 |
| 测试 | WpfSmoke **35 项**：缩略图成功/PNG 头、PICKAT 命中 `TxtTitle` |

已知限制：Adorner 只在有 AdornerLayer 的元素上显示（窗口根内容通常有）；拾取高亮不跟随鼠标悬停（v1 点击后才画框）。

## 5.10 M5 打包与待实机验证（2026-11-07）

- `pack-arch.ps1 -Arch wpf` 产出 `dist/qscope.arch.wpf-1.0.0.qs`（约 31KB）；`ArchPacks.targets`
  的 Build/Publish 两段都会把 WPF 包按安装布局暂存到 `plugins/qscope.arch.wpf/`。
- HostSmoke 覆盖：4 包注册、WPF kind/badge、fixture 分型、`RequiresPythonRuntime=false`。
- **尚未做**：真实 QScope 界面点开 WPF 工程的端到端人工验收（打开→树→属性改→保存→预览→写回）、
  从 NAS 安装/卸载 WPF 包的流程验证。建议用 fixture 的**副本**试写回，避免改动仓库文件。

## 5.11 启动失败修复（2026-11-07）

现象：打开 WPF 工程点启动，报 `Cannot start process because a file name has not been provided.`

根因：主壳的 `_session` 在构造时取**第一个**探针提供者（PyQt），与工程类型无关；WPF 工程被交给
PyQt 会话，`RuntimePath` 为空 → `ProcessStartInfo.FileName` 为空 → 该英文异常。

修复：

1. `ArchitectureRegistry.CreateProbeSession(kind)`：按 `Manifest.Kind` 选会话；指定 kind 但无包认领时返回 null
   （绝不拿别的会话顶替）。
2. 主壳 `_session` 改为可切换；`AttachSession()` 抽出事件订阅；打开非网页工程时 `SwitchProbeSession(rec.Kind)`。
3. PyQt 会话加防御：`pythonExe` 为空/不存在时给出中文错误，不再抛 `Process.Start` 英文异常。
4. 回归：HostSmoke 新增 3 条会话选择断言；UiSmoke 改为断言“首页 Offline + pyqt/wpf 分别创建对应会话”。
   全量：0 警告、HostSmoke PASS、UiSmoke 122、WebSmoke/Viewport PASS、Python 27。

## 5.12 包内探针路径修复（2026-11-07）

现象：启动报“包内探针缺失：host\...\bin\Debug\net8.0-windows\agent\hooks\...”。

根因：`WpfProbeSession` 用 `AppContext.BaseDirectory` 找 `agent`，指向**宿主**输出目录；而 agent 随包
发布在 `plugins\qscope.arch.wpf\agent\`。WpfSmoke 恰好把 agent 拷到自己输出根，所以测试没暴露。

修复：`FindAgentDir()` 先找 `typeof(WpfProbeSession).Assembly.Location` 同级的 `agent\`（包目录 /
冒烟输出），再退回 `AppContext.BaseDirectory\agent`。HostSmoke 增加“WPF 会话能找到包内 agent”回归
（反射调用 `FindAgentDir`，校验 hooks/probe 两个文件都在）。

## 5.13 属性覆盖 / 选中预览 / 悬停识别线（2026-11-07）

用户实测反馈三点，对应修复：

| 现象 | 根因 | 修复 |
|---|---|---|
| 改了很多属性又“弹回去” | 面板里颜色（fg/bg）、窗口透明度（windowOpacity）、窗口位置尺寸（x/y/w/h）等编辑器一直在，但探针没实现对应 SET，被拒后下一次收树还原 | 补 fg/bg（BrushConverter）、windowOpacity、x/y/w/h、checked、radius（Border）、value 的读写；面板能力位 `HoverEditable`/`RadiusEditable`：WPF 无 QSS hover，隐藏悬浮色；圆角只给 Border |
| 选中控件没有预览图 | 没实现 `SELECT`：宿主选中节点会发 `SELECT:<id>`，PyQt 探针会回写预览 PNG | 探针 `SELECT\|id\|path`：渲染元素本身（未布局则退回窗口）；会话轮询预览文件并 `OnPreview`，改属性后自动重刷 |
| 开启拾取没有识别线，必须先点一下 | 只在点击时画 Adorner，没有悬停跟踪 | 拾取时注册 `PreviewMouseMove` 类处理器，鼠标移到哪红框跟到哪；光标切十字；`PICK_OFF`/`CLEAR` 复位 |

WpfSmoke 扩到 **42 项**（前景色、勾选、选中预览 PNG、面板能力位）。回归：0 警告、HostSmoke PASS、
UiSmoke 122。

说明：`fg/bg` 读回的是 `SolidColorBrush` 的十六进制；渐变/图片刷子不回读（面板显示空）。

## 5.14 宿主链路自测（2026-11-07，不再靠人工验收）

新增 `tests/WpfHostSmoke`：不直接 new 探针会话，而是构造真实 `MainWindow`，模拟工程态后走
`SwitchProbeSession → BtnStart_Click → RenderTree → RenderPropsCore` 全链路。

| 断言 | 覆盖点 |
|---|---|
| 按 kind 切到 WPF 会话 / 启动收到树 / 无模板碎片 | 宿主选会话与注入 |
| 面板文本编辑器存在并可改，改后树里保持新值 | 面板 → debounce → SET → 回树，**“改了又弹回”回归** |
| TextBlock 不显示背景色、Button 显示并可改且保持 | `BgEditable` 能力位（TextBlock 无 Background） |
| 选中后 `PreviewImage.Source` 非空 | `SELECT` → `OnPreview` 宿主接线 |
| `PATCH_ALL` 生成补丁；`APPLY` 后 XAML 含新文本/新背景色 | 面板改动 → 源码回写全链路 |
| 缩略图抓取、停止后不运行 | 首页封面 / 生命周期 |

结果：16 项 PASS（连续两次）。其余回归：HostSmoke PASS、UiSmoke 122、WpfSmoke 42、
WebSmoke/Viewport PASS、Python 27。

同时修复：`OpenProjectRecord` 的离线检查补上 `wpf`，包缺失时给中文提示而不是继续空开会话。

## 5.15 修复“WPF 功能包未加载”误报与测试污染（2026-11-07）

用户截图里 19 个工程卡片、其中 16 个是 `wpf-host-smoke`，且所有 WPF 卡片都提示“功能包未加载”。

两个独立原因：

1. **误报“包未加载”**：会话改成打开工程时才按 kind 创建后，首页 `_session` 是 `OfflineProbeSession`；
   `OpenProjectRecord` 仍用 `_session is OfflineProbeSession` 判断包是否可用 → 已安装的 WPF 包被误判。
   修复：改用 `ArchitectureRegistry.MissingReason(kind).Length > 0`，只判断包是否真的缺失。
2. **工程库被测试污染**：`WpfHostSmoke` 走真实 `BtnStart_Click`，宿主会把 `_current` 写进
   `%APPDATA%\QScope\projects`；每跑一次多一张临时卡片（16 次运行 → 16 张）。
   处理：清理 16 个 `wpf-host-smoke` 条目（保留用户原有 3 个）；测试改为运行前快照、结束后原样还原工程库。
   现在 WpfHostSmoke **改为真的调用 `OpenProjectRecord`**（17 项断言），既覆盖刚修的误报，也不再留垃圾。

顺带：缩略图渲染前 `UpdateLayout()`，避免刚显示时抓到空白图。

## 5.16 树选中即高亮（2026-11-07）

之前只有拾取模式才给目标控件画 Adorner；用户在树里点节点时目标窗口没有任何标记。

修复：

- `SELECT` 处理里除了渲染预览图，还记住 `_selectedElement` 并调用 `ShowAdorner`（2px 红框）；
- 拾取悬停仍临时替换红框；`PICK_OFF` 时恢复“树选中”的红框，而不是清空；
- 拾取点击选中的控件会写回 `_selectedElement`，退出拾取后框仍留在该控件上；
- `CLEAR` 清空选中态；元素已关闭（`PresentationSource` 为空）时不恢复。

验证：WpfSmoke 增加“选中即高亮：目标窗口画了红框”（读探针日志 `select-highlight: <id>`），43 项 PASS；
WpfHostSmoke 17 项 PASS。若某控件没有 AdornerLayer，探针日志会写 `select-highlight-skip`。

## 5.17 下划线/删除线/悬浮态（2026-11-07）

用户实测：下划线、删除线点了没反应；面板里没有悬浮态。

| 能力 | 实现 |
|---|---|
| 下划线 / 删除线 | 统一走 `TextDecorations`：TextBlock 直接设；Button/CheckBox 等 ContentControl 的字符串 Content 会被包成 TextBlock（字体/前景色从父级继承），再设装饰。两个开关可叠加 |
| 文本读写兼容 | 包装后 `text` 读写、树上的显示文本、字体信息都改为识别 `Content as TextBlock`，不会因为换内容而丢字 |
| 悬浮态 | WPF 没有 QSS `:hover`：`MouseEnter` 记下原前景/背景色、`MouseLeave` 恢复；面板的“悬浮文字/悬浮背景”重新显示（`HoverEditable=true`） |
| 命中归属 | 拾取/悬浮命中按钮里的文字时，归属到 ContentPresenter 的宿主控件（Button），不是模板 TextBlock；排除窗口模板的 ContentPresenter，避免全归到 Window |
| XAML 回写 | `underline/strikeout` 只允许 TextBlock 写 `TextDecorations`；Button 等运行时包装的不写（否则生成非法 XAML），进 `Skipped`；悬浮态需要 Style Trigger，暂不回写 |

测试：WpfSmoke **47 项**（下划线、删除线叠加、悬浮生效/离开恢复、命中宿主控件），WpfHostSmoke 17 项。

仍不支持（UI 上已隐藏或明确拒绝）：TextBlock 背景色（无 Background）、Button 圆角（无 CornerRadius）、
边框/阴影/内边距（面板暂无对应编辑器）。这些需要 WPF 专用的 Style/Template 通道，后续单独做。

## 5.18 WPF 样式段 + “改完弹回”根因（2026-11-07）

补上 WPF 专用样式段（面板“WPF 样式”）：

| 属性 | 运行时 | XAML 回写 |
|---|---|---|
| 内边距 `padding` | Control/Border `Padding`，支持 `1` / `水平,垂直` / `左,上,右,下` | `Padding` |
| 边框粗细 `borderThickness` | Control/Border `BorderThickness` | `BorderThickness` |
| 边框颜色 `borderBrush` | Control/Border `BorderBrush`（BrushConverter） | `BorderBrush` |

**关键根因**：宿主增量刷新树用 `NodeDisplayChanged` 判断“要不要 CopyNodeData”。这个判定与拷贝清单是
**逐字段硬编码**的，新加的字段（Radius / Padding / BorderBrush / BorderThickness / ScreenX 等）没加进去，
于是探针明明改了、宿主却认为“没变化”，面板与树一直显示旧值——这才是“改了又弹回去”的通用原因，
不只是某个属性没实现。已把新字段全部补进 `NodeDisplayChanged` 与 `CopyNodeData`。

顺带修掉：`NewGroup()` 已自动把分组挂到 `PropsPanel`，滚动条样式段和 WPF 样式段又手动 `Add` 了一次，
会抛“Visual 已经是另一个 Visual 的子级”；两个重复 Add 已删（滚动条那段是既有隐患）。

测试：WpfSmoke **49 项**（内边距、边框粗细/颜色）、WpfHostSmoke **20 项**（面板改内边距后树里保持、
写回包含 Padding）。

## 5.19 全面审计与加固（2026-11-07）

对协议、生命周期、产物定位、写回编码做了一轮系统检查，发现并修复：

| 风险 | 后果 | 修复 |
|---|---|---|
| 命令文件覆盖写，探针 150~200ms 才轮询一次 | 连续改多个属性时只剩最后一条命令，表现为“有些改动没生效” | 改为追加队列：每行 `序号\|命令`，探针按序号递增消费；会话写入加锁 |
| 未上报 `OnChangedCount` | 宿主标题不显示“N 处未保存”，离开工程不拦截 | 每次收树按 diff 条数上报；CLEAR/APPLY/停止归零 |
| `FindExe` 取 bin 下任意 exe | 项目 bin 里有多个可执行文件时可能启动错程序 | 按 csproj `AssemblyName`（或项目名）找对应 exe，找不到就构建，不再猜 |
| 写回统一 `File.WriteAllText` | 原本带 UTF-8 BOM 的 XAML 会被去掉 BOM | 读写都检测并保留 BOM |
| `WaitForLogAsync` 超时返回 `""` | 宿主用 `== null` 判超时，空串会被当成“有结果” | 超时返回 `null` |
| `CLEAR` 不改树 | 宿主“未保存”计数要等下一次刷新才归零 | CLEAR 后立即 `DumpTree` |
| 退出残留临时文件 | `%TEMP%` 累积 | 停止时清理 cmd/diff/pick/preview/tree |

测试：WpfSmoke 增至 **52 项**（连发 5 条 SET 不丢、未保存计数 SET>0 / CLEAR=0），WpfHostSmoke **21 项**
（标题显示未保存计数）。全量：HostSmoke PASS、UiSmoke 122、WebSmoke/Viewport PASS、Python 27。

测试隔离补充：宿主测试若被超时强杀，finally 可能不执行；下次启动会先清理 `wpf-host-smoke` 残留条目，
再快照工程库，保证不污染用户工程列表（当前 3 个工程保持不变）。

## 5.20 绑定提示 / TextBlock 背景 / 写回合并（2026-11-07）

| 能力 | 实现 |
|---|---|
| 绑定覆盖提示 | 改属性前查 `BindingOperations.GetBindingExpression`；命中时写 notice 文件，会话轮询后进宿主底部日志（WinExe 的 stdout 不可靠，已弃用） |
| TextBlock 背景 | 运行时用一层 `Border` 包住 TextBlock：迁移 Grid/Canvas/Dock/尺寸/边距/ZIndex；包装层在树里透明穿透，**控件 id 与 x:Name 都不变**；XAML 回写对自闭合标签生成 `<Border Background>` 包裹 |
| 多属性写回冲突 | 之前每个属性单独按偏移打补丁，同一标签多次插入会互相覆盖（实测把 XAML 拼坏）。现在**每个控件生成一个最终标签、整段替换**，所有属性（文本/字号/背景/内边距…）一次合并 |
| 结构补丁拼接 | `Replacement` 曾整份赋值给文件，导致内容只剩一段；改为按偏移替换 |
| 控件名保护 | 包装/装饰/写回全程不改 `x:Name`、不改运行时 `Name`；测试断言包装前后 id/名称不变 |

测试：WpfSmoke **59 项**（TextBlock 背景生效、id/名字不变、XAML 出现 Border 且 x:Name 保留、绑定提示进日志），
WpfHostSmoke **24 项**（面板改 TextBlock 背景、写回 XAML 结构合法）。全量回归全绿。

仍不支持：阴影（需 Effect 属性元素，尚无编辑器）。

## 5.21 Button 圆角：受控模板（2026-11-07）

不走“整主题替换”，用一份**受控小模板**实现圆角，运行时与源码一致：

- 模板只包含 `Border + ContentPresenter`：`Background/BorderBrush/BorderThickness/Padding` 全部
  `TemplateBinding` 回原属性，圆角只加在 Border 上；
- 状态视觉用透明度：悬停 0.92、按下 0.82、禁用 0.5（不猜主题色，避免换主题后颜色错）；
- 运行时 `XamlReader.Parse` 生成模板；`radius<=0` 恢复原模板；
- 面板：`RadiusEditable` 对 Button 打开，复用“圆角”编辑器；
- XAML 回写：对自闭合 `<Button .../>` 生成成对标签 + `<Button.Template>`；**其他属性合并在同一个
  起始标签里**，`x:Name` 不变。非自闭合 Button 明确跳过（需要手工加 Template）。

测试：WpfSmoke **62 项**（圆角生效、内容/名字不变、写回模板 + `XDocument` 结构合法），
WpfHostSmoke **27 项**（面板改圆角 → 树保持 → 写回含 `CornerRadius`）。全量回归全绿。

限制：模板是静态的，不继承主题的按下边框色（用透明度代替）；带子元素的自闭合以外 Button 不支持回写。

## 5.22 阴影（2026-11-07）

同样走“运行时 + 源码”：

| 项 | 实现 |
|---|---|
| 运行时 | `DropShadowEffect`：颜色（含 alpha）、模糊半径、深度；关闭时恢复控件原 Effect |
| 面板 | WPF 样式段新增「阴影」开关、阴影颜色、阴影模糊、阴影深度（TextBlock 也展示，因为 Effect 挂在任意元素上） |
| XAML | 自闭合元素生成 `<X.Effect><DropShadowEffect .../></X.Effect>`；与 Button 圆角模板可同时生成；TextBlock 背景+阴影生成 `Border > TextBlock + Effect` 组合 |
| 安全 | 属性元素必须与真实标签同名；自定义控件（`local:Xxx`）会跳过并给出原因，避免生成非法 XAML |

测试：WpfSmoke **65 项**（阴影运行时、Button Effect、TextBlock 背景+阴影合并、XDocument 结构合法），
WpfHostSmoke **30 项**（面板勾选阴影 → 树保持 → 写回 Effect）。

限制：只支持自闭合元素；关闭阴影暂不回写（需要删除已有 Effect）；自定义控件需手工改 XAML。

## 5.23 全面检查（第二轮，2026-11-07）

| 发现 | 处理 |
|---|---|
| 结构补丁固定用 `\n`，Windows 工程是 CRLF → 混合换行污染 diff | 按文件检测换行，生成内容统一用文件自身换行；补 CRLF 单元测试 |
| TextBlock 首次改背景没有旧值，撤销栈记不到 | `ReadProp(bg)` 对 TextBlock 返回 `""`；`bg=""` 清除背景；补撤销测试 |
| 下划线与删除线共用 `TextDecorations`，写回互相覆盖 | 读取现有值后合并，输出 `"Underline, Strikethrough"`；补合并测试 |
| TextBlock 包 Border 后，命中测试落在包装层导致拾取/悬浮失效 | `FindNodeOwner` 识别包装 Border 并下钻到内部控件 |
| TextBlock 包 Border 后，选中预览只渲染文字看不到背景 | `RenderElement` 改为渲染外层 Border |
| TextBlock 父级不是 Panel/Border 时仍显示“背景色”，改了必失败 | `BgEditable` 仅在能包 Border 的父级下为 true |
| 自定义控件（`local:Xxx`）写成 `<Xxx.Effect>` 是非法 XAML | 结构补丁要求标签名与类型名一致，否则跳过并给出原因 |

测试：WpfSmoke **68 项**、WpfHostSmoke **30 项**；HostSmoke PASS、UiSmoke 122、WebSmoke/Viewport PASS、
Python 27；工程库仍为 3 个。仍未处理：重复保存后 TextBlock 背景可能再包一层 Border（需要解析已有父 Border 并更新其 Background）。

## 5.24 重复保存与测试稳定性（2026-11-07）

- 已包 Border 的 TextBlock 再改背景：检测“TextBlock 是某个 Border 的唯一子元素”，直接更新父 Border 的
  `Background`，不再套第二层；同时把该控件的其它属性写回内部 TextBlock。补单测（应用补丁后 `XDocument` 合法、
  `<Border` 只出现一次）。
- 消除两处测试竞态：未保存计数改为等事件到达；选中高亮改为等探针日志出现 `select-highlight`。
  连续 3 次 WpfSmoke 全绿（69 项）。

仍未处理：关闭阴影/删除圆角模板的源码回写（需要删除已有的属性元素）；带子元素的非自闭合标签结构补丁。

## 5.25 选中高亮全架构统一（2026-11-08）

以 Qt 探针的现有视觉为基准，统一三套架构在目标程序里的高亮：

| 状态 | 颜色 | 线型 | 实现 |
|---|---|---|---|
| 树选中 | `#FF3296` | 1.5px 虚线 | Qt overlay；WPF Adorner；网页定位闪烁 |
| 拾取悬停 | `#3B82F6` | 1.5px 虚线 | Qt `QEvent.MouseMove`；WPF `PreviewMouseMove`；网页 `mousemove` |

- WPF：`PickBox` 从 2px 实线红改为 1.5px 虚线，按状态传色；拾取点击后保持选中色；
- 网页：overlay 从 2px 实线 + 10% 填充改为 1.5px 虚线、无填充，悬停蓝 / 定位闪烁粉；
- Qt：原本就是该规范，未改动；
- Android：设备端没有 overlay 通道（只有坐标拾取），本轮不伪造；若需要，得做“截图叠加”方案。

测试：WpfSmoke **71 项**（新增选中/悬停颜色断言），WpfHostSmoke 30；HostSmoke/UiSmoke/WebSmoke/
Viewport/Python 全绿（Viewport 有一次 WebView2 清理卡住，单跑通过，属既有环境抖动）。

## 5.26 WPF 源码定位与去 Qt 化文案（2026-11-08）

用户反馈：WPF 工程属性面板出现“无（Qt 内部创建，非用户代码）”，且拿不到源码位置。

- 探针启动时扫描工程内 `.xaml`（跳过 `bin/obj`），建 `x:Name → 文件:行号` 索引；
  节点出树时带 `SrcFile/SrcPath/SrcLine`，宿主“源码定位”直接显示 `...\MainWindow.xaml:16`。
- 未命名控件不再说 Qt：WPF 显示“未找到（控件没有 x:Name，或由模板/代码创建）”。
- 面板“修改方式”按架构切换：WPF 为“属性改动实时生效；点「保存修改」时写回 XAML…”，
  Qt 保留原来的 300ms/回车说明。
- 通用 UI 文案去掉 PyQt 专属词：“显示 Qt 内部件”→“显示内部件”、“选择工程（自动识别 PyQt / 网页）”
  →“选择工程（自动识别架构）”。

测试：WpfSmoke **72 项**（命名控件带 `MainWindow.xaml:16`），WpfHostSmoke **35 项**
（WPF 面板无 Qt 专用文案、源码定位显示 XAML 行号）。

限制：同名 `x:Name` 出现在多个 XAML 时取首个匹配；C# 代码里 `new` 的控件仍无法定位。

## 六、测试计划

| 层 | 内容 |
|---|---|
| `tests/WpfSmoke`（新增，控制台 + STA） | 启动 fixture（带钩子）→ 等树 → 断言节点数/命名节点 → `SET` 改 `Background`/`FontSize` → 读回运行时值 → 在临时副本上回写 XAML 并断言文本 → `UNDO` → `THUMB` 产出合法 PNG |
| `HostSmoke` | 注册表断言：WPF 清单 id/kind/badge/priority；包缺失时 `MissingReason("wpf")` 有文案 |
| `UiSmoke` | “支持的架构”出现 WPF 卡片；WPF 工程态模式标签/解释器栏隐藏（离屏假记录） |
| `run_all.py` | 不纳入（需要 .NET 桌面运行时）；与 HostSmoke 同级的“需真实桌面”归类 |
| 回归红线 | 任何主壳/契约改动后，既有 UiSmoke/HostSmoke/WebSmoke/ViewportSmoke/run_all 必须全绿 |

## 七、里程碑与验收

| 阶段 | 交付 | 验收标准 |
|---|---|---|
| **M0** 契约与主壳泛化 | v9 契约、Python 校验按能力、模式标签/入口分支、三包 api 同步 | 全量回归绿；PyQt 行为不变（截图对比） |
| **M1** 包骨架 + 注入 + 读树 | WPF 包、启动钩子、`TREE` 命令、WpfSmoke 骨架、fixture | WpfSmoke：3 秒内出树，节点含命名/未命名样本；包缺失时主壳正常 |
| **M2** 属性热改 | `SET/SETMANY`、白名单、TypeConverter、绑定提示、`UNDO` | 改 `Background/FontSize/Text` 后目标窗口即时变化；绑定属性有提示 |
| **M3** XAML 回写 | 文本补丁器、确认 diff、备份/撤销 | 命名元素回写 100% 命中；未命名元素走确认；模板内元素明确拒绝 |
| **M4** 预览/拾取（V1 必做） | `THUMB`/`SHOT`、Adorner 拾取、`PICK_ON/OFF` | 右侧列缩略图；点选目标控件能选中树节点 |
| **M5** 打包与文档 | `pack-arch.ps1`/targets、arch.json 1.0.0、文档端口表加一行、远程上传 | 从 NAS 安装/卸载/重启生效；`dotnet publish` 根目录无 WPF 依赖泄漏 |

## 八、风险与限制

| 风险 | 影响 | 应对 |
|---|---|---|
| `DOTNET_STARTUP_HOOKS` 对 single-file/AOT 无效 | 部分目标无法注入 | 启动前检测（deps.json 是否存在/单文件标志），明确报错 |
| .NET 6/7 目标 | 钩子版本不匹配 | 钩子 netstandard2.0 + 探针 net6.0-windows，覆盖 6/7/8/9；.NET Framework 明确不支持 |
| XAML 元素定位启发式 | 无名元素回写错位 | 强制确认 diff；置信度低默认拒绝 |
| 绑定属性被本地值覆盖 | 用户以为“改了没用/重启失效” | 改动前提示；日志留痕；可加“跳过绑定属性”开关 |
| 模板/UserControl 内部元素 | 无法回写 | v1 明确拒绝并标注原因 |
| 钩子依赖解析失败 | 目标进程启动即崩 | 钩子只做最小加载，异常一律吞掉并写日志，绝不影响目标启动 |
| 性能（大树） | 枚举卡顿 | 上限 5000 节点、限深/限宽；枚举在 Dispatcher 空闲时进行 |
| 杀软误报 | 注入类行为敏感 | 钩子由环境变量加载、非远程线程；文档说明；必要时加签名 |

## 九、交付物

1. `plugins/QScope.Arch.Wpf/`（源码 + 打包产物 `dist/qscope.arch.wpf-1.0.0.qs`）。
2. `tests/fixtures/wpf_demo/`、`tests/WpfSmoke/`。
3. 契约 v9 + 三包 api 同步 + HostSmoke/UiSmoke 增量断言。
4. 文档：`architecture-extension-points.md` 端口表与检查表补 WPF 行；本文档完成后归档到 `plugin-architecture-plan.md`。
