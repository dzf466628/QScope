# 架构扩展点（端口清单）

> 目的：主壳不认识 PyQt / 网页 / WPF / 安卓 的具体类型，只认下面这些接口。
> **新增一个架构 = 加一个功能包 + 在注册表加一行**，不改主壳的分支。
> 每加/改一个端口，就把 `ArchitectureApi.Version` +1，并同步发新包。

---

## 一、端口一览

| 端口 | 位置 | 作用 | 谁实现 |
|---|---|---|---|
| `IArchitectureDescriptor` | `sdk/.../Contracts/ArchitectureContracts.cs` | "我是谁"：清单 + 分型器。只实现这一层，工程库就能认出这个架构 | 每个功能包 |
| `IProjectProbe` | 同上 | "我认领哪些文件夹"：`Priority` + `Detect(folder)` → `ProjectMatch(Kind, Entry, DisplayName)` | 每个功能包 |
| `IProbeEngineProvider` | 同上 | 提供探针引擎（`CreateProbeSession()`）；`RequiresPythonRuntime` 决定主壳是否显示解释器栏/强制校验 python | PyQt / WPF 等功能包 |
| `IWebEngineProvider` | 同上 | 提供网页引擎（`CreateWebController(host, EngineUi)`）；浏览器由包创建，宿主只挂 `IWebModeController.View` | HTML 功能包 |
| `IAndroidWorkspace` / `IAndroidEngineProvider` | 同上 | 安卓门面：连接状态、树、命中测试、点击、布局索引、截图、触摸拾取、MCP 快照、对话框入口 | Android 功能包 |
| `IMcpCommandHandler` | `sdk/.../Contracts/IMcpCommandHandler.cs` | 包自带 MCP 工具的执行入口：工具声明在包的 `mcp.json`，调用经命令通道转到主壳再分发给包 | 需要扩 MCP 面的功能包 |
| `EngineUi` | 同上 | 主壳交给引擎的 UI 引用：Owner / Tree / PropsScroll / PropsPanel（浏览器由包自建，见 `IWebModeController.View`） | 主壳 |
| `IHostServices` | 同上 | 主壳给功能包的能力：控件树、属性面板、弹窗、取色、MCP 快照、历史回写、用户设置代理 | 主壳 `MainWindow` |
| `IProbeSession` | `sdk/.../Services/IProbeSession.cs` | 探针会话契约：`Start(ProbeLaunchContext)` / Stop / SendCommand / 事件 / 缩略图。启动参数不再绑死 python（`RuntimePath` 可空） | 各探针包 |
| `ArchitectureManifest` / `arch.json` | `ArchitectureContracts.cs` + 包目录 | 清单：id / name / version / apiVersion / minShellVersion / assembly / kind / badge / badgeColor / dependencies | 每个功能包 |
| `ArchDependency.Mode` | 同上 | 依赖来源：`bundled` / `auto-fetch` / `project-provided` / **`shell`** / `optional` | 清单 |
| `ArchitectureManifestReader` | `sdk/.../Contracts/ArchitectureManifestReader.cs` | 解析 + 校验（id 字符集、apiVersion、入口程序集存在），**安装与加载共用** | SDK |
| `ArchitecturePackageScanner` | `sdk/.../Contracts/ArchitecturePackageScanner.cs` | 扫描 `plugins/<id>/arch.json`：只发现 + 校验，不加载程序集 | SDK |
| `ArchitectureRegistry` | `host/.../Services/ArchitectureRegistry.cs` | 注册表：分型排序、`FindByKind`、`BadgeFor` | 主壳 |
| `build/pack-arch.ps1` | `build/` | 打包：publish → 校验入口 → 排除 `mode:"shell"` → `.qs`（本质 zip）+ sha256 | 仓库脚本 |

### 清单字段（`arch.json`）

| 字段 | 说明 | 例子 |
|---|---|---|
| `id` | 全局唯一，小写字母/数字/`.`/`-`/`_` | `qscope.arch.pyqt` |
| `name` | 设置页展示名 | `PyQt` |
| `version` | 包版本（与主壳 `VERSION` 无关，可独立发版） | `1.0.0` |
| `apiVersion` | **必须等于** `ArchitectureApi.Version` | `9` |
| `minShellVersion` | 低于此版本的主壳不加载 | `1.3.12` |
| `assembly` | 入口程序集文件名（相对包根） | `QScope.Arch.PyQt.dll` |
| `kind` | 工程记录里的主类型；`ArchitectureRegistry.FindByKind` 靠它找包 | `pyqt` |
| `badge` / `badgeColor` | 工程卡片徽标文字 / 底色 | `PyQt` / `#FF3296` |
| `dependencies` | 依赖声明；SDK 必须写 `mode:"shell"` | 见下 |

```json
"dependencies": [
  { "id": "qscope.sdk", "mode": "shell", "version": "1.0.0" }
]
```

> **`shell` 必须写**：`QScope.Sdk.dll` 由主壳提供。打进包里会出现两份契约程序集，
> 类型身份不一致 → `is IHostServices` 判断失败、`InvalidCastException`。打包脚本会按
> `mode:"shell"` 自动把它从 zip 里删掉。

---

## 二、包目录布局

安装后（zip 解压根）与开发态（构建产物）**必须是同一种结构**：

```
plugins/
  qscope.arch.html/
    arch.json
    QScope.Arch.Html.dll
    Microsoft.Web.WebView2.*.dll          ← 浏览器依赖随包（宿主不带 WebView2）
    runtimes/...
  qscope.arch.pyqt/
    arch.json
    QScope.Arch.PyQt.dll
    QScope.Arch.PyQt.deps.json
    agent/                                ← Python 探针随包（sitecustomize.py + qscope_probe/）
  qscope.arch.android/
    arch.json
    mcp.json                              ← 包自带的 MCP 工具声明（android_tap）
    QScope.Arch.Android.dll
    QRCoder.dll                           ← 仅本包用的第三方依赖
  qscope.arch.wpf/
    arch.json
    QScope.Arch.Wpf.dll
    agent/
      hooks/QScope.Arch.Wpf.Hook.dll      ← 启动钩子（netstandard2.0，由 DOTNET_STARTUP_HOOKS 加载）
      probe/QScope.Arch.Wpf.Probe.dll     ← 进程内探针（net6.0-windows，钩子反射调用 Install()）
  qscope.design-md/
    design-md/                            ← 可选资源（不是架构包，扫描器不认识它）
```

- 开发态由 `build/ArchPacks.targets` 在**构建后与发布后**各复制一份（宿主与 UiSmoke 已导入）；
  `QScope.Sdk.*` 与 `*.pdb` 不复制，规则与 `pack-arch.ps1` 一致。
- 包内自带的运行时资源（如 PyQt 的 `agent` 探针）**不走 Content 复制**：ProjectReference 会把
  内容项带进宿主输出。由 `ArchPacks.targets` 与 `pack-arch.ps1` 按包名分支从仓库目录拷入。
- `arch.json` **不要**设成 `CopyToOutputDirectory`：多个包同名，会在宿主 publish 时撞同一相对路径
  （NETSDK1152）。它只作嵌入资源，磁盘布局由 targets / 打包脚本从源码目录复制。
- `QScope.Sdk.dll` 永远不进包：由主壳提供，两份会导致契约类型身份不一致。
- 扫描器读 `plugins/*/arch.json`；加载器按清单里的 `assembly` 反射创建。
  没有 `arch.json` 的目录（如 `qscope.design-md`）扫描器直接忽略，可作纯资源放置。

## 三、数据流

```
arch.json ──► ArchitectureManifest ──► ArchitectureRegistry.Descriptors
                                        │
用户「添加工程」 ─────────────────────► Detect(folder)
                                        │  按 Priority 从大到小问每个 Prober
                                        ▼
                                  ProjectMatch(kind, entry, name)
                                        │
                                        ▼
                                  ProjectRecord（工程库）
                                        │  卡片徽标 = BadgeFor(kind)
                                        ▼
                            （构造窗口时）能力接口按需取引擎
                                        │
                                        ▼
                    IProbeSession / IWebModeController（常驻，跨工程复用）
```

**优先级语义**：数字大的先问。当前 `PyQt=40` > `Html=30` > `Wpf=20` > `Android=10`（目录里既有 `main.py`
又有 `index.html` 时按 PyQt 算——历史行为，拆包不能变）。

> **两种探针形态**：PyQt 是**外部进程注入**（`python main.py` + `PYTHONPATH` 指向 agent 目录）；
> WPF 是**进程内注入**（`DOTNET_STARTUP_HOOKS` 挂钩子，钩子反射加载探针 dll）。
> 两者都实现 `IProbeSession`，主壳不需要区分——差别只在包自己 `RequiresPythonRuntime` 的取值。

---

## 四、新增一个架构包（检查表）

1. **建工程**：`plugins/QScope.Arch.X/QScope.Arch.X.csproj`
   - `net8.0-windows`，`ImplicitUsings`、`Nullable` 开；需要 WPF 就 `UseWPF=true`
   - `ProjectReference` → `sdk/QScope.Sdk/QScope.Sdk.csproj`
   - `<Using Include="QScope.Sdk" />`
2. **写清单** `arch.json`：`apiVersion` 必须等于当前契约版本；`dependencies` 里写 `qscope.sdk / shell`。
3. **csproj 带上清单**：只嵌入，**不要** `CopyToOutputDirectory`（多包同名会撞宿主 publish 路径）：
   ```xml
   <EmbeddedResource Include="arch.json" LogicalName="QScope.Arch.X.arch.json" />
   ```
   嵌入是为了让包**自报 id/版本**（同一份文件，不手抄）；包根那份磁盘清单由
   `ArchPacks.targets`（开发态）与 `pack-arch.ps1`（打包）从源码目录复制。
4. **写分型器** `XProjectProbe : IProjectProbe`：给出 `Priority` 与 `Detect`，返回 `ProjectMatch(kind, entry, name)`。
5. **写描述符** `XArchitecture : IArchitectureDescriptor`：`Manifest` 用
   `ArchitectureManifestReader.FromAssembly(...)` 读嵌入清单，`Prober` 返回分型器。
6. **注册**：不用改主壳——把包放进 `plugins/<id>/` 即被扫描到（内置列表为空）。
7. **打包**：`powershell -ExecutionPolicy Bypass -File build\pack-arch.ps1 -Arch x`
   （脚本的 `$map` 加一行 `x = "plugins\QScope.Arch.X\QScope.Arch.X.csproj"`）。
8. **测试**：HostSmoke 的 `RunArchitecturePortChecks` 加一条分型用例；`arch.json` 的 id/kind/badge 与
   代码里读出来的一致（注册表用例已覆盖版本与 id）。
9. **要跑起来**：实现对应能力接口（`IProbeEngineProvider` 或 `IWebEngineProvider`）。
   全新引擎类型需要先在 SDK 定义接口、再在主壳里加驱动——这是加新模式的真实成本。
10. **要扩 MCP 面**：包根放 `mcp.json`（工具名/描述/入参 schema），包实现 `IMcpCommandHandler`，
    打包脚本把 `mcp.json` 一并打进 `.qs`（参考 Android 包）；宿主 `agent\mcp_server.py` 不用改。
11. **包要自带运行时依赖/资源**：第三方 dll 直接作为包引用随 publish 进包（如 QRCoder、WebView2）；
    脚本类资源（如 PyQt 的 `agent\` 探针）在 `pack-arch.ps1` 加包名分支拷入，并在
    `ArchPacks.targets` 给开发态补同样的复制。
12. **要多程序集（如钩子 + 探针）**：子项目单独建，TFM 可以不同（WPF 的钩子是 `netstandard2.0`、
    探针是 `net6.0-windows`——钩子要和目标进程的运行时都兼容）。`pack-arch.ps1` 里有
    `if ($manifest.id -eq "qscope.arch.wpf")` 这样的分支把两个产物拷到 `agent/hooks` 与 `agent/probe`；
    主包 csproj 用 `ProjectReference` 保证构建顺序，但不引用它们的类型。

### 常见坑

| 现象 | 原因 |
|---|---|
| 主壳认不出新工程 | `Priority` 被其它包抢了，或 `Detect` 返回 null；用 HostSmoke 的分型用例定位 |
| 卡片徽标还是 "PyQt" | `arch.json` 没写 `kind`/`badge`，或 `kind` 与 `ProjectRecord.Kind` 不一致 |
| 加载时报 `InvalidCastException` | 包里打进了 `QScope.Sdk.dll`（漏写 `mode:"shell"`） |
| 打包脚本中文报错/乱码 | `.ps1` 必须 UTF-8 **BOM** + CRLF；读中文 JSON 用 `[IO.File]::ReadAllText(path, UTF8)` |
| 改了契约旧包还能加载 | 忘了 `ArchitectureApi.Version++`，或包里的 `apiVersion` 没跟着改 |
| 包被拒：需要主壳 x.y.z 或更高 | 清单 `minShellVersion` 高于当前主壳（取程序集版本）；要么升级主壳，要么降包的最低版本要求 |
| 包被拒：minShellVersion 不是合法版本号 | 写成 `1.3`/`v1.3.12` 之类；必须是 `x.y.z`（可带 `.0`） |
| 宿主输出根目录出现包的运行时（WebView2/QRCoder…） | 主壳的 `ProjectReference` 没写 `Private="false"`——包的 NuGet 运行时会顺着引用漏进宿主 |
| 包里多了别家架构的依赖，或宿主多了探针/资源 | 资源别用 `Content` 复制（会随 ProjectReference 流进宿主输出）；按包名在 targets / pack 脚本里拷 |
| WPF 树里全是 Border/ContentPresenter，选不到真控件 | 视觉树把控件模板展开了：`TemplatedParent != null` 的元素不建节点、只透传子元素；再加 TextBoxView/AdornerLayer 黑名单 |
| 启动钩子到底加载没有 | 钩子写 `%TEMP%\QSCOPE_hook_<sid>.log`（pid/runtime/base/probe-loaded）；探针写 `QSCOPE_wpf_<sid>.log` |
| 子工程源码被根工程重复编译（AssemblyInfo 冲突） | 包根 csproj 要 `Compile Remove="Hook\**;Probe\**"`，钩子/探针各自独立工程 |
| `UiNode.Name` 显示成控件名而不是文本 | `Name` 是显示文本（PyQt 语义）；控件名放 `ObjectName`，WPF 里优先取 `Text` 再退回自动化名 |
| 包内 agent 资源被打进宿主输出 | 钩子/探针别用 Content；由包自身 Build target 拷进 `agent\`，打包脚本再收进 `.qs` |
| 重复 TREE / UNDO 没有反应 | 命令文件按内容去重会把第二次相同命令吃掉；命令要带序号（`#n`）或每次唯一 |
| 宿主撤销没生效 | 宿主走的是 `UNSET:<id 去首字符>:prop`（不是 `UNDO`）；探针要按 (id, prop) 记录首次改动前的值 |
| XAML 回写把文件重排了 | 不要用 XDocument 重写；按起始标签做文本替换（保留注释/空白/属性顺序），写前备份 |
| 回写补丁行号对不上 | 补丁按原文件偏移生成、按偏移倒序应用；行号只用于预览展示，不要拿它做写入定位 |
| 一进拾取模式就自动选中上次的控件 | 拾取结果文件按 mtime 轮询；进入拾取时先把基准时间戳设为“现在”，否则旧文件会被当成新点击 |
| 缩略图/命令都写同一个 cmd 文件，偶发丢命令 | 每条命令带自增序号，探针按整文件内容判断新旧；写文件前不要并发覆盖 |
| 打开新架构工程启动报 `file name has not been provided` | 主壳按第一个 provider 建了会话；必须按 `Manifest.Kind` 选会话（`CreateProbeSession(kind)`），指定 kind 找不到包时不要退回别的会话 |
| 包内 agent/探针“缺失”，但文件明明在包里 | 别用 `AppContext.BaseDirectory`（那是宿主/测试输出根）；要从 `Assembly.Location` 同级找包内资源 |
| 属性面板改完又“弹回原值” | 编辑器是通用面板无条件给出的，但探针没实现对应 SET。要么补属性读写，要么用能力位（`HoverEditable`/`RadiusEditable`）隐藏；别让用户改一个必然被拒的值 |
| 选中控件没有预览图 | 宿主选中会发 `SELECT:<id>`；探针要渲染元素 PNG，会话轮询后 `OnPreview(path)` 通知宿主 |
| 面板显示“背景色”但控件没有 Background | 通用面板会无条件给背景色；用 `BgEditable`（默认 true）按控件能力隐藏，别让用户改必然被拒的值 |
| 首页打开工程提示“功能包未加载”，但包明明在 | 不要用当前会话实例判断可用性（懒加载时首页是 Offline）；查 `ArchitectureRegistry.MissingReason(kind)` |
| 跑一次宿主测试，工程库多一堆卡片 | 宿主启动会 `ProjectStore.Save`；测试必须快照 `%APPDATA%\QScope\projects` 并在 finally 原样还原 |
| 连续改多个属性，部分不生效 | 命令通道若是“覆盖写文件 + 定时轮询”，中间命令会被吃掉；必须追加队列（`序号|命令`）按序消费 |
| 宿主保存一直等到超时 | `WaitForLogAsync` 超时要返回 `null`；返回空串会被宿主当成有结果 |
| 启动到了 bin 里另一个 exe | 产物定位必须按 csproj `AssemblyName` 匹配，找不到就构建，不要取“任意最新 exe” |
| 新架构的选中/悬停高亮各画各的 | 统一规范：选中 `#FF3296`、悬停 `#3B82F6`，1.5px 虚线；不要用实线粗框 |
| 工程卡片徽标按标签文字写 DataTrigger | 颜色必须由包自己声明：`arch.json` 的 `badgeColor`；宿主按 kind 读，改文案/加架构都不用改 XAML |

## 工程卡片徽标配色

`arch.json` 必填 `badgeColor`（`#RRGGBB`），主壳用 `ArchitectureRegistry.BadgeColorFor(kind)` 读取；
缺省或非法值回退中性灰 `#5F5E5A`。当前四个包的分配：

| 架构 | badgeColor | 依据 | 白字对比度 |
|---|---|---|---|
| PyQt | `#3776AB` | Python 官方蓝 | 4.84 |
| WPF | `#512BD4` | .NET 官方紫 | 7.94 |
| HTML | `#C2410C` | HTML5 橙加深 | 5.18 |
| Android | `#2E7D32` | Android 绿加深 | 5.13 |

新增架构：选一个与上表色相明显不同的颜色，并保证白字对比度 ≥ 4.5。宿主不写死任何 kind 分支。

## 架构一致性清单（2026-11-08 交叉检查结果）

四套架构（PyQt / WPF / 网页 / Android）的公共能力对齐情况：

| 能力 | PyQt | WPF | 网页 | Android |
|---|---|---|---|---|
| 选中/悬停高亮（#FF3296 / #3B82F6，1.5 虚线） | overlay | Adorner | 页面 overlay | 宿主截图框 |
| 源码定位 | 探针上报 文件:行号 | x:Name 索引 → 文件:行号 | HtmlLocator → 入口 HTML 行号 | 布局索引 → XML |
| 徽标颜色 | arch.json | arch.json | arch.json | arch.json |
| 未保存计数 | OnChangedCount | OnChangedCount | ChangesCount（保存按钮计数） | 改动即写 XML |
| 悬浮态改色（hover） | QSS `:hover` 规则块 | MouseEnter/Leave 事件 | 注入 `<style>` 的 `:hover` 规则 | 无（触屏无 hover） |
| 撤销（UNSET/Ctrl+Z） | 全属性：状态样式/布局参数/图片替换均入栈（本轮补齐） | 全属性；首次改动旧值 null 记空串=清除（本轮补齐） | UndoPlan | 写入即源码，历史可回滚 |
| 源码回写覆盖 | 常态样式/文本/几何/布局参数/图片路径；styleSheet 整段替换（含 :hover） | 常态属性+结构（Template/Effect）；悬浮态暂不支持（有明确跳过原因） | 常态样式+文本+hover 规则（需 id） | 属性写回 XML + 可选构建安装 |
| 架构专属文案隔离 | “Qt 内部创建”仅 Qt 用 | 有 WPF 专用措辞 | 自有面板 | 自有对话框 |

规则：新增架构时，以上能力要么实现，要么在面板里明确说明“为什么没有”，不要借用别的架构的兜底文案。

---

## 五、开发纪律（新架构必读）

### 5.1 先写测试程序，再写包

- 每个新架构必须自带最小 **fixture**：`tests/fixtures/<kind>_demo/`（参照 `tests/fixtures/pyqt_demo`）。
- fixture 至少包含：主窗口；按钮 / 输入框 / 文本 / 列表 / 嵌套布局各一；
  **有名字和无名字的控件都要有**（分别验证回写锚点与回退策略）；至少一个可回写属性样本。
- 开发顺序固定：分型器认领 fixture → 读树 → 属性修改 → 回写 → 断言；
  **只允许对 fixture 操作**，不拿用户工程当试验田。
- 用例必须挂进 `run_all.py` 或 `HostSmoke`；没有自动化用例的包不合并。

### 5.2 隔离红线

- 包只能通过 SDK 契约与主壳交互；“要改主壳才能适配” = 先停下，改契约（升 `ArchitectureApi.Version`）
  或改设计，不许绕过去。
- 优化主程序不得破坏既有架构：改完主壳必须跑全部既有回归
  （UiSmoke / HostSmoke / WebSmoke / ViewportSmoke / `run_all.py`），“修 A 坏 B”不算完成。
- 共享面（`App.xaml` 主题键、`ModalShell`、`QSCOPE_*` 协议）只增不改语义；必须改时对所有架构做行为/截图对比。
- 依赖只进自己的包：包内 NuGet 运行时靠 `Private="false"` 防漏进宿主；包间不得互相引用；
  测试数据与临时目录按 kind 命名空间隔离。

### 5.3 模拟器优先（实时画面与验收环境）

“指哪修哪”以能实时看到目标界面为准，取材从省事到费事：

1. **平台模拟器 / 无头模式优先**：Android 用 AVD（对包来说就是一个 adb 设备）；Qt 用
   `QT_QPA_PLATFORM=offscreen`；HTML 用本地 dev server / `file://`。
2. **.NET 系的“模拟器”就是目标程序本体**：fixture 本地启动 + 启动钩子注入，树与截图都从它来。
3. **真机 / 真实环境是加分项，不是门槛**；真机专属路径（驱动、签名、厂商系统）不得成为测试依赖。

渲染能力阶梯（新架构按此逐步补齐，HTML 包是体验基线）：

树与属性面板 → 回写 + 确认 diff → 截图/缩略图（复用 `IProbeSession` 的 thumbnail / screenshot 事件）
→ 拾取 overlay（参考 PyQt `_Overlay`）→ 右侧列实时画面（参考 Android 整列投屏）。

### 5.4 其它硬约束

- **协议版本化**：`QSCOPE_*` JSON 需带版本号并向后兼容（用户可能只升级宿主，或只升级包）。
- **MCP 工具命名空间**：包自带工具用 `<kind>_` 前缀（先例 `android_tap`），避免跨包撞名。
- **降级完整**：包缺失时相关入口隐藏（先例「按网址打开」），`Offline*` 实现必须齐全。
- **性能预算**：5000 节点内秒级出树；诞生栈抓取要有开关，且只记录用户工程栈帧
  （参考 Qt 版按 workdir 过滤）。
- **文档同步**：新包在本文端口表加一行自己的条目；契约版本变了，
  三处一起改——`ArchitectureApi.Version`、各包 `arch.json`、本文示例。

---

## 六、实现现状

| 环节 | 现在 |
|---|---|
| 注册 | 内置为空；三个包全部来自 `plugins/*/arch.json` + 反射创建 |
| 查看 | 工具 → **支持的架构…**：本地卡片 + 远端未安装卡片（可安装/卸载/更新） |
| 加载失败 | 单包隔离：清单不合法 / 缺程序集 / 无实现类 → 跳过该包，`MissingReason(kind)` 把原因带到打开工程的提示 |
| 会话（PyQt/网页） | 主壳只依赖 `IProbeSession` / `IWebModeController`；由能力接口在窗口构造时创建，缺失时降级为空实现 |
| 安装 / 卸载 / 更新 | 卡片按钮 + `.qs` 校验；卸载写墓碑（`.uninstalled-<id>`），扫描器跳过；装卸后需重启生效 |
| 远程 | `PackUpdates` 从 NAS `packs/` 目录拉取清单与包，按 id 取最高版本 |

相关文档：`docs/plugin-architecture-plan.md`（决策与实施记录）、`docs/optimization-backlog.md`（OPT-060）。
