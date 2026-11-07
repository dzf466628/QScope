# QScope 架构插件化 · 实施计划

> 状态：P1 已完成（2026-11-06），P2 待开工
> 范围：把 PyQt / HTML / Android 三条探测链路改成"主壳 + 可插拔功能包"；
> 首页露出菜单栏；新增「设置 → 支持架构」。
> 本文只记录已定决策与分期，不重复 README 的既有能力说明。

---

## 一、已定决策（不要重新讨论）

| # | 决策 | 理由 / 边界 |
|---|---|---|
| D1 | **真插件**：删除 = 代码文件消失，不是隐藏入口 | 用户明确要求；不接受 tombstone 式"假删除" |
| D2 | 安装/更新/删除后**重启生效** | WPF 的 DataTemplate、事件订阅会拖住 collectible ALC；DLL 加载期间被锁 |
| D3 | 更新源 = **现有 NAS**（`UpdateSource.BaseUrl` 下 `arch/`），不另建服务 | 与整包更新同一条链路；`architectures.json` 由 `BaseUrl` 派生，不新增地址配置 |
| D4 | **没有离线包**；安装与更新一律联网 | 用户明确否定离线导入；未配置地址 = NAS 上还没有清单，不是"离线模式" |
| D5 | 依赖随功能包：WebView2 固定版、adb、MCP 用 embeddable Python | 用户要求"尽量不让用户自己下载搜索"；.NET 运行时已随安装包 |
| D6 | 被测工程的 Python/PyQt6 **不随包**，只做检测与协助安装 | 它是目标进程的运行环境，换掉会破坏被测工程 |
| D7 | Android **本期不做插件化**，后续"完全优化安卓"时整体搬迁 | 现在给安卓套接口等于提前重构一遍 |
| D8 | 下载完成 / 主程序升级后**自动提示** | 提示需遵守"不打断"规则：目标在跑、有未保存改动时不提供"立即重启" |

## 二、目标结构

```
QScope.exe（主壳，常驻）
 ├─ 窗口骨架：菜单 / 树容器 / 属性面板容器 / 日志 / 状态栏 / 会话栏
 ├─ 工程库 · 设置 · 更新 · MCP 宿主 · 插件加载器
 ├─ QScope.Sdk.dll（契约 + 节点模型 + 宿主服务接口）
 └─ %APPDATA%\QScope\arch\<id>\<version>\
      ├─ QScope.Arch.PyQt.dll   + agent/（Python 探针，零第三方依赖）
      ├─ QScope.Arch.Html.dll   + lib/ + native/ + runtime/(WebView2 固定版) + assets/probe.js
      └─ Android：本期仍在主壳内，设置页显示「内置 · 后续支持卸载」
```

安装包在过渡期的职责：首次安装释放随包架构到 `%APPDATA%\QScope\arch`；
升级只更新已存在的架构目录，**不复活已删除的**（Inno 侧按目录存在性判断）。

## 三、契约（P2 落地）

```csharp
IArchitecturePlugin : IDisposable
    ArchitectureManifest Manifest        // id / 名称 / 版本 / apiVersion / minShellVersion / 依赖 / 徽标
    IProjectProbe Prober                 // Detect(folder) -> ProjectMatch?
    Task<IModeSession> EnterAsync(IHostServices host, ProjectRecord project)

IModeSession : IDisposable
    FrameworkElement? SidePanel          // 右侧专属列（浏览器 / 真机画面），无则 null
    Task LeaveAsync(); Task ReloadAsync();
    bool CanSave; Task SaveAsync();
    void RenderNode(object node)

IHostServices                            // Tree / Props / Log / Status / Preview / Dialog / Settings / Telemetry
```

`SidePanel` 是关键：主壳只提供空容器与列宽比例，不再判断"网页要浏览器、安卓要截图"。

## 四、分期与验收

| 期 | 内容 | 验收 |
|---|---|---|
| **P1** | 首页露出菜单栏；依赖工程的菜单项加 Gate；修正安卓入口绕过收尾流程 | **已完成 2026-11-06**：首页可点开菜单；运行/编辑在首页禁用；启动注入在首页被拒；切到 Android 工程先确认并停进程。UiSmoke 113 项、Python 回归 26/26、0 警告 |
| **P2** | 抽 `QScope.Sdk`；PyQt / HTML 变独立程序集；定包格式与 `arch.json` | **进行中**：SDK 已抽出（2026-11-06），宿主与 4 个测试工程改为引用；插件程序集与包格式未做。验收同前 |
| **P3** | 设置页「支持架构」：状态 / 禁用 / 删除；安装器改为首次全量、升级只更新已存在；重启生效提示 | 删除后文件消失、入口消失、工程库卡片显示"架构未安装"；重启提示在目标运行时禁用"立即重启" |
| **P4** | NAS 发布 `arch/architectures.json`；客户端消费清单：检查 / 后台下载 / 校验 sha256 / A、B 两类提示 | 断网静默、哈希错拒绝、版本不兼容可回退、下载 200MB 有进度 |

未来：安卓完全优化后，按同一契约搬出主壳（接口届时已被两个实现验证）。

## 五、P1 实施细节（本次）

1. 根 Grid 首行 `80` → `Auto`；菜单与会话栏拆成上下两块，会话栏 `x:Name="SessionBar"`、`MinHeight=52`。
2. `LibraryRoot` 由 `Row=0 / RowSpan=3` 收为 `Row=1 / RowSpan=2`：首页覆盖工作区与状态栏，不再盖住菜单。
3. 新增 `SyncProjectGate()`：统一设置 `SessionBar` 可见性、`MenuRun` / `MenuEdit` / `MenuItemInternal` / `MenuItemHidden` / `MenuHomeItem` 的 `IsEnabled`。调用点：`ShowLibrary`（首页）、`OpenProjectRecord`、`MenuOpenUrl`、`OpenAndroidWorkspace`（工程态）。
4. `OpenProjectRecord`：把 Android 分支移到"确认离开 + 收尾"之后；`OpenAndroidWorkspace` 重置 `_changedCount`。

## 六、风险与边界
- **首页菜单的 Gate 必须用代码统一设置**，不要靠 XAML 绑定：菜单子项在 Popup 的独立可视树里，`RelativeSource AncestorType=Window` 取不到。
- **删除的后果要按远端状态说真话**：远端未配置时提示"无法恢复，只能重装 QScope"，不能只写"可重新下载"。
- **插件是进程内原生代码**：P4 至少做 sha256 + size 校验；签名位预留，开放下载前必须补。
- **不改**：`EntryProbe.Detect` 的三类硬编码本期保留（P2 再改成插件遍历）；安卓的异步回调守卫等随"安卓优化"一起处理。

## 七、P2 进展（2026-11-06）

**已完成：SDK 抽取（程序集边界第一步）**

- 新增 `sdk/QScope.Sdk/`：
  - `Models/UiNode.cs`（含 `TreeSnapshot` / `PatchEdit` / `SourcePatch` 等）
  - `Models/ProjectRecord.cs`（`ProjectRecord` / `ProjectUiState` / `ProjectStats` / `ProjectPath`）
  - `Models/AndroidUiNode.cs`（从 `AndroidUiDump.cs` 顶部抽出，解析逻辑仍留宿主）
  - `Profiling/ElementProfile.cs`、`Profiling/UiNodeFacts.cs`
  - `Contracts/ArchitectureContracts.cs`（`IArchitecturePlugin` / `IModeSession` / `IProjectProbe` / `IHostServices` / `ArchitectureManifest`）
- 宿主 `QScope.Host.csproj` 改为 `ProjectReference` + 全局 `using QScope.Sdk`。
- 测试工程：`HostSmoke` / `WebSmoke` / `WebAcceptance` 删掉 4 个"链源码"项改引用 SDK；`UiSmoke` 增加 SDK 引用。`QScope.sln` 新增 `sdk` 解决方案文件夹。
- 验证：`dotnet build QScope.sln -warnaserror` 0 警告；UiSmoke 113 项；Python 回归 26/26。

**已完成（2026-11-06 第二轮）：HTML 纯逻辑出壳 + 宿主解耦**

- 新增 `plugins/QScope.Arch.Html`（引用 SDK，**不依赖 WebView2**）：`WebNode` / `WebNodeFacts` /
  `WebTreeMerge` / `WebTreeFilter` / `WebPatcher` / `CssPatcher` / `HtmlLocator` / `PagePathMapper` /
  `UndoPlan` / `ElementCapture` / `WebViewport` / `BrowserFailureThrottle`。
  跨程序集后有 4 个 `internal` 类型改 `public`（`UndoPlan` / `ElementCapturePolicy` /
  `WebTreeFilter` / `WebPatcher.LooksLikeUtilityClasses`）。
- 宿主对 `WebNode` **零类型依赖**：`CountWebNodes()` 移进控制器（`CountNodes()`）；树选中改为
  `_web.TrySelect(object)`；MCP 网页快照参数改 `object`。`MainWindow` 里只剩注释提到它。
- 测试工程：HostSmoke / WebSmoke / WebAcceptance / ViewportSmoke 由"链源码"改为引用功能包；
  UiSmoke 增加引用；`QScope.sln` 新增 `plugins` 文件夹。
- 验证：`dotnet build QScope.sln -warnaserror` 0 警告；UiSmoke 113；WebSmoke PASS；Python 26/26。

**已完成（2026-11-06 第三轮）：WebBridge 出壳 + 探测脚本随包**

- `WebBridge`（561 行）搬进 `QScope.Arch.Html`，并把它依赖的 `EntryProbe` / `TaskTimeout`
  下沉到 `QScope.Sdk`（功能包不该反向引用宿主）。
- `inject/probe.js` 搬进功能包，改成 **EmbeddedResource**（`LogicalName=QScope.Arch.Html.inject.probe.js`）。
  加载顺序：本程序集嵌入资源 → 输出目录 `inject/probe.js` → 旧的 `Web/inject/probe.js`（兼容）。
  不再用 `pack://application`——那是主壳的资源 URI，功能包独立加载后不成立。
- WebView2 托管依赖（NuGet）移到功能包；宿主仍保留该包（`_browser` 控件由主窗创建）。
- 跨程序集后有 5 个成员放开为 public：`BuildElementRectScript` / `TryParseElementRect` /
  `TryParseElementRectEx` / `BuildElementScreenshotParams` / `ElementRect`。
- 测试：WebSmoke 不再链接桥源码，改为引用功能包；probe.js 从功能包源码目录读取。
- 验证：`dotnet build QScope.sln -warnaserror` 0 警告；UiSmoke 113；WebSmoke PASS（含
  "按网址打开"用例，即嵌入脚本的真实加载路径）；Python 26/26。

**结论修正：不需要 `NodeBase`。** 树模板本来就没有 `DataType`，宿主只要不判节点类型即可；
硬抽基类反而要改 `Kids` 的泛型类型（`ObservableCollection<UiNode>`），收益为负。

**已完成（2026-11-06 第四轮）：WebModeController 出壳——HTML 包闭环**

- `IHostServices` 升到 **apiVersion 2**：新增 `Owner` / `Confirm` / `Info` / `Warn` / `Error` /
  `Ask`（`AskResult` + `AskOption`）/ `PickColor` / `ExportMcpSnapshot` / `ApplyWithHistory`。
  `MainWindow` 直接实现该接口，功能包不再引用任何宿主类型。
- `WebModeController`（1,784 行）与 `WebPatchDialog`（208 行）搬进功能包；控制器里
  `_owner is MainWindow` 改为 `_host.ExportMcpSnapshot(...)`，取色器改走 `_host.PickColor`。
- 为解耦下沉到 SDK：`ChangeEdit/ChangeFile/ChangeEntry`（历史模型）、`PropInput`
  （字体/对齐/步进）、`DebouncedCommit`（停顿即提交）。
- 宿主 `host/QScope.Host/Web/` 目录**已不存在**；`MainWindow` 对功能包只剩两行：
  字段声明与 `new WebModeController(this, this, Tree, PropsScroll, PropsPanel, _browser)`。
- 验证：`dotnet build QScope.sln -warnaserror` 0 警告；UiSmoke 113；WebSmoke PASS；Python 26/26。

**P2 结论**：HTML 链路的代码、探测脚本与 WebView2 托管依赖**全部在包内**；宿主只剩一个静态构造点
（`_web` 字段 + 构造调用）。P3 把这里改成按清单反射创建后，删除目录即真正删除功能。

**已完成（2026-11-06 第五轮）：PyQt 服务层出壳**

- 新建 `plugins/QScope.Arch.PyQt`（不依赖 WPF）：`ProbeSession`（636 行）、`ProbeCleanup`（进程残留判定）。
- 唯一宿主依赖 `ProjectStore.HistoryKeep` 改为 SDK 的 `HistoryPolicy.Keep`（单一来源，探针 env 同读）。
- 宿主 `MainWindow` / `McpDialog` 改为引用功能包；HostSmoke 不再链源码。
- 验证：`HostSmoke` 对真实 PyQt 夹具工程跑通注入（树 11 次 / preview / thumb / history / cleanup 全 OK）、
  UiSmoke 113、WebSmoke PASS、Python 26/26、解决方案 0 警告。

**已完成（2026-11-06 第六轮）：PythonLocator 出壳**

- 从 `MainWindow.PythonLocator.cs` 抽出 250 行纯探测逻辑，成为 `QScope.Arch.PyQt.PythonLocator`
  （venv / 注册表 / 常见目录 / py 启动器 / PATH / PyQt6 自检 + 缓存）；宿主该文件只剩 27 行
  （`BtnPython_Click` 的选文件动作）。
- 额外收益：`VSCode` 的 `where code.cmd` 也走同一个 `PythonLocator.WhereExecutable`，不再有两份
  PATH 查找实现。
- 宿主 4 处调用点改为 `PythonLocator.*`；无残留探测方法。
- 验证：HostSmoke 真实 PyQt 工程 PASS（树 16 次 / thumb / history / cleanup）、UiSmoke 113、
  WebSmoke PASS、Python 26/26、解决方案 0 警告。

**已完成（2026-11-06 第七轮）：包格式与清单校验**

- 两个功能包各自带 `arch.json`（id / name / version / **apiVersion 2** / minShellVersion /
  assembly / badge / dependencies）；`None + CopyToOutputDirectory` 随构建输出。
- SDK 新增 `ArchitectureManifestReader`：解析 + 校验（id 字符集、apiVersion 必须等于主壳、
  入口程序集必须存在）。安装与加载共用同一套规则，避免"装上了但用不了"。
- `build/pack-arch.ps1`：publish → 校验入口程序集 → **排除 `mode:"shell"` 的依赖**
  （`QScope.Sdk.dll` 由主壳提供，两份会导致契约类型身份不一致）→ zip + sha256。
  实测：`qscope.arch.html-1.0.0.zip`（16 项）、`qscope.arch.pyqt-1.0.0.zip`（4 项），均不含 SDK。
- HostSmoke 增加 6 条清单用例（读取 / 字段 / 版本不匹配 / 缺程序集 / 坏 JSON / 缺清单）。
- 验证：0 警告；HostSmoke PASS（新增 `arch-manifest ok`）；UiSmoke 113；WebSmoke PASS；Python 26/26。

**边界结论：属性面板留在主壳，不搬进 PyQt 包。** `MainWindow.Props.cs` 同时渲染 PyQt 与安卓节点
（`_android` 的布局索引 / 点击 / 长按 / 属性编辑），搬进 PyQt 包会把 `AndroidWorkspace` 一起拖进去。
它是"共享节点的共享属性面板"，属于壳；PyQt 包的职责是探针会话与解释器定位，已闭环。

**已完成（2026-11-06 第八轮）：端口落地（描述符 / 注册表 / 徽标）**

- 契约拆出 `IArchitectureDescriptor`（清单 + 分型器）；`IArchitecturePlugin` 继承它再加 `EnterAsync`。
  apiVersion → **3**（两个 `arch.json` 同步）。
- 两个包各写 `XProjectProbe` + `XArchitecture`：清单从**嵌入的 `arch.json`** 读取——与打包脚本
  读同一份文件，不再手抄 id/版本。
- 宿主新增 `ArchitectureRegistry`：按 `Priority` 分型（PyQt 40 > Html 30 > 安卓兜底）、`FindByKind`、
  `BadgeFor`。`MainWindow.DetectKind` 与 `ProjectStore` 的迁移分型都改走它。
- `ProjectCard.KindLabel` 改由清单 `badge` 决定——新增架构不用回主壳加 case。
- HostSmoke 新增 7 条端口用例（注册表 / 版本一致 / 优先级 / 网页 / 安卓兜底 / 认不出）。
- 新增 `docs/architecture-extension-points.md`：端口表、清单字段、数据流、新增架构 9 步检查表、常见坑。
- 验证：0 警告；HostSmoke PASS（`arch-manifest` + `arch-ports`）；UiSmoke 113；WebSmoke PASS；Python 26/26。

**已完成（2026-11-06 第九轮）：「支持的架构」窗口（只读）**

- 工具菜单新增 **支持的架构…** → `Views/ArchitecturesDialog.cs`：直接遍历
  `ArchitectureRegistry.Descriptors`，按清单展示徽标 / 名称 / 版本 / id / 主类型 / 入口程序集 /
  最低主壳 / 依赖（含 `mode` 中文说明）/ 分型优先级；安卓未拆包单独注明。
- 新增功能包不需要改这个窗口：它只认 `IArchitectureDescriptor` + `ArchitectureManifest`。
- UiSmoke 增场景 `dlg-16-支持的架构`（渲染 + 断言两条 id 与「接口 v3」），总数 113 → **114**。
- 验证：0 警告；UiSmoke 114；HostSmoke PASS；WebSmoke PASS；Python 26/26。
- 踩坑：**GUI 测试不能并行跑**——本轮把 WebSmoke 与 HostSmoke 同时启动后，HostSmoke 在
  收树循环里被拖到超时（exit 124）；单独重跑 40 秒内 PASS。已写入项目长期记忆。

**已完成（2026-11-06 第十轮）：包扫描器（P3 地基）**

- SDK 新增 `ArchitecturePackageScanner`：扫描 `<pluginsRoot>/<id>/arch.json`，**只发现 + 校验、不加载程序集**；
  目录不存在返回空列表（"没装包"是正常状态）。
- 「支持的架构」窗口新增「磁盘上的包（plugins\）」区块：列出可用 / 不可用及原因（版本不符、缺入口程序集）。
- HostSmoke 架构端口用例从 7 条增到 **12 条**（+ 只列有清单的目录 / 可用 / 版本不符 / 缺程序集 / 目录不存在）。
- 验证：0 警告；HostSmoke PASS；UiSmoke 114；WebSmoke PASS；Python 26/26。

**已完成（2026-11-06 第十一轮）：统一包目录布局**

- 新增 `build/ArchPacks.targets`：构建后把每个包的产物按**安装布局**复制到
  `$(OutDir)plugins/<id>/`（arch.json + 入口 dll + 依赖），排除 `QScope.Sdk.*` 与 `*.pdb`，
  规则与 `pack-arch.ps1` 一致。宿主与 UiSmoke 已导入。
- 效果：开发态与安装态的包结构相同，「支持的架构」窗口里的磁盘包从"未发现"变成两个"可用"；
  P3 的反射创建有真实路径可用。
- 验证：0 警告；UiSmoke 114（截图已核对）；HostSmoke PASS；WebSmoke PASS；Python 26/26。

**已完成（2026-11-06 第十二轮）：注册表接扫描器 + 反射创建**

- `ArchitectureRegistry` 变成"内置 + 磁盘"两层：内置两包优先；`plugins/<id>/arch.json` 里的新包
  按清单 `assembly` 反射创建 `IArchitectureDescriptor`（要求无参构造），**同 id 以内置为准**
  （内置包在输出根还有一份拷贝，再加载会得到第二份程序集，类型身份不一致）。
- 单包失败隔离：清单不合法 / 程序集缺失 / 无实现类 / 实现自报 id 与清单不一致 →
  进 `Rejected`，不影响其它包与主壳启动。
- 「支持的架构」窗口：磁盘包在卡片右上标"· 磁盘包"，下方"未加载的包"直接列原因。
- HostSmoke 架构用例 12 → **15**（反射创建、坏包隔离、同 id 去重）。
- 验证：0 警告；HostSmoke PASS；UiSmoke 114；WebSmoke PASS；Python 26/26。
- **修正（全量验收时发现）**：两个包都把 `arch.json` 标成 `CopyToOutputDirectory`，宿主
  `dotnet publish` 时两份同名清单撞同一相对路径（NETSDK1152），发布直接失败。改为清单只作
  嵌入资源；安装/开发布局由 `ArchPacks.targets` 与 `pack-arch.ps1` 从源码目录复制，
  并新增 `AfterTargets="Publish"` 的整理目标——分发目录同样是 `plugins/<id>/`。
- **修正**：`minShellVersion` 此前只显示、从不校验（与文档不符）。现在
  `ArchitectureManifestReader.Validate` 会解析并按主壳版本比较，非法版本号直接拒绝；
  `ArchitectureRegistry.ShellVersion` 取程序集版本（当前 1.3.12），HostSmoke 增加两条用例。

**已完成（2026-11-06 第十三轮）：PyQt 包彻底脱离主壳**

- SDK 新增 `IProbeSession`（Start / Stop / SendCommand / 8 个事件 / 缩略图 / 日志等待）与
  `AgentLocator`；`PythonLocator` 从 PyQt 包下沉到 SDK（主壳本来就要用它）。
- `ProbeSession : IProbeSession`；主壳字段改为 `IProbeSession`，由
  `ArchitectureRegistry.CreateProbeSession()` 从**已加载的 pyqt 包**反射创建；
  包缺失时降级为 `OfflineProbeSession`（主壳照常启动，PyQt 工程不可用）。
- 宿主 `QScope.Host.csproj` 对 PyQt 改为 `ReferenceOutputAssembly="false"`：只保留构建顺序，
  **不参与编译**；输出根不再有 `QScope.Arch.PyQt.dll`，运行时只从 `plugins/qscope.arch.pyqt/` 加载。
- `BuiltinDescriptors()` 只剩 HTML；PyQt 描述符改由磁盘扫描得到。
- 测试：HostSmoke 补 `VERSION` 版本号并导入包布局（否则 1.0.0 的测试进程会把 1.3.12 的包判为过旧）；
  架构端口用例 17 条。UiSmoke 增 2 条（探针可从 plugins 创建、描述符来源为磁盘），总数 **116**。
- 验证：0 警告；HostSmoke PASS；UiSmoke 116；WebSmoke PASS；Python 26/26；
  `dotnet publish` 成功，发布根无 PyQt dll、`plugins/<id>/` 完整。
- **未做（有意）**：`IArchitecturePlugin.EnterAsync` 与 HTML 包去静态引用。前者对 PyQt 只能是空壳
  （PyQt 的会话流程仍在主壳），后者要把 `WebNode` 等类型移出接口或先抽网页会话，属独立一轮。

**已完成（2026-11-06 第十四轮）：HTML 包也脱离主壳 —— 静态引用清零**

- SDK 新增 `IWebNode` / `IWebNodeStyle` / `IWebModeController`（30 个成员）；`WebViewport` 视口算法下沉 SDK。
- `WebNode : IWebNode`、`WebStyleInfo : IWebNodeStyle`、`WebModeController : IWebModeController`
  （节点/根列表用显式实现，包内仍用完整模型，不把 DOM 类型搬进契约程序集）。
- 主壳 `_web` 改接口，由 `ArchitectureRegistry.CreateWebController(...)` 反射创建；
  缺失降级 `OfflineWebModeController`（壳照常启动，网页工程打不开）。
- 宿主 csproj 对 HTML 也改 `ReferenceOutputAssembly="false"`；`BuiltinDescriptors()` 清空——
  **两个包都只从 `plugins/` 加载**，宿主源码里只剩两处反射用的类型名字符串。
- 验证：0 警告；UiSmoke **118**（+2 条断言：`_web`/`_session` 的实际实现类型来自功能包）；
  HostSmoke PASS；WebSmoke PASS；Python 26/26；`publish` 根目录 **0 个** `QScope.Arch.*.dll`。
- **未做（有意）**：`IArchitecturePlugin.EnterAsync` 两个包都没实现。原因见下节。

**已完成（2026-11-06 第十六轮）：契约重设计 v5（删掉 EnterAsync）**

- 删除 `IArchitecturePlugin.EnterAsync` 与 `IModeSession`：它们假设"每工程一个会话"，
  而主壳的引擎是窗口级常驻（跨工程复用）。两个包都实现不了，留着只会产生空方法。
- 改成**能力接口**：
  - `IProbeEngineProvider.CreateProbeSession()`（PyQt）
  - `IWebEngineProvider.CreateWebController(host, EngineUi)`（HTML）
  能力"有就提供"：将来安卓包不需要被迫实现探针/网页接口。
- `EngineUi` 承载壳持有的 UI 引用（Owner/Tree/PropsScroll/PropsPanel/Browser）；
  浏览器控件用 `object` 传，契约不绑死 WebView2。
- 注册表两个工厂改为遍历 `Descriptors` 找能力接口，**宿主源码里的反射类型名字符串清零**。
- `ArchitectureApi.Version` → **5**，两个 `arch.json` 同步；HostSmoke 增两条能力断言。
- 验证：0 警告；HostSmoke PASS；UiSmoke 119（「接口 v5」）；WebSmoke PASS；Python 26/26；
  publish 根目录 0 个包 dll；两个 zip 均为 api 5、无 SDK。

**已完成（2026-11-06 第十五轮）：多架构 / 多工程稳定性**

- 功能包缺失不再静默：`ArchitectureRegistry.MissingReason(kind)` 返回具体原因
  （接口版本不符 / 缺入口程序集 / 加载失败 / 未安装）。打开 PyQt/网页工程与「启动注入」
  都会先给出明确提示，而不是进一个空工作区让用户以为工程坏了。
- HostSmoke 新增「同架构多工程」用例（7 条）：A/B 两个目录、B 换入口文件名，
  验证各自能启动/收树、进程干净退出、PID 不同、`DataDirFor` 按工程隔离。
- UiSmoke **119**（+1：两个包缺失原因为空）。
- 验证：0 警告；HostSmoke PASS（`two-project ok`）；UiSmoke 119；WebSmoke PASS；Python 26/26。

**进行中（2026-11-06 第十七轮）：安卓拆包 · 第一步（服务层）**

- 新建 `plugins/QScope.Arch.Android`（`arch.json` / `kind=android` / api 5），把 12 个
  `Services/Android*.cs`（约 2300 行：adb、层级解析、布局索引、XML 编辑、输入、历史、
  触摸拾取、MCP 快照）整体迁入，命名空间改为 `QScope.Arch.Android`。
- `McpSession` 下沉 SDK：令牌必须全进程唯一，放主壳或包里都会各自生成、互相拒绝。
- 测试钩子（`DirOverride` / `ResetForTests`）保持 internal，用 `InternalsVisibleTo("HostSmoke")`。
- 宿主暂时仍**静态引用**该包（编译期），行为不变；HostSmoke 改为引用包、不再链接源码。
- 验证：0 警告；UiSmoke 119；HostSmoke PASS（含全部安卓端口用例）；WebSmoke / Python 未受影响。
- **尚未完成**：`Views/Android*.cs`（依赖宿主 `ThemedDialog`）、`MainWindow.Android*.cs` 工作区、
  MCP 快照钩子、打包脚本与 prober；静态引用移除要等这些搬完。

**已完成（2026-11-07 第十八轮）：安卓拆包 · 第二步（对话框）**

- `ModalShell`（弹窗外壳：主题色 / 标题栏 / Section / Row / Divider）下沉 SDK，宿主与所有包共用一份。
- `AndroidConnectDialog`（含 Controls）、`AndroidPropsDialog` 迁入安卓包；确认弹窗改走
  `IHostServices.Confirm`，不再直接调宿主 `ThemedDialog`。
- `IHostServices` 增加设置代理（`AndroidProjectPath` / `AndroidLastHost` / `SaveSettings`），
  包不再引用宿主 `AppSettings`；契约版本 → **6**，三个 `arch.json` 同步。
- 验证：0 警告；UiSmoke 119（安卓连接窗/改属性窗离屏渲染正常）；HostSmoke PASS；WebSmoke PASS；
  Python 26/26；html/pyqt 重新打包为 api 6。

**已完成（2026-11-07 第十九轮）：安卓拆包收尾 —— 静态引用清零**

- SDK 新增 `IAndroidWorkspace` 门面（17 个成员：连接状态 / 树 / 命中测试 / 点击 / 布局索引 /
  截图 / 触摸拾取 / MCP 快照 / 两个对话框入口）与 `IAndroidEngineProvider`；
  `AndroidLayoutMatch` 下沉 SDK（宿主属性面板显示"文件:行号"）。
- 安卓包新增 `AndroidArchitecture`（描述符 + `AndroidProjectProbe`，priority 10）与
  `AndroidWorkspaceFacade`（包住 `AndroidWorkspace`、两个对话框、`AndroidTouchPick`、MCP 快照）。
- 主壳：`_android` 改接口，`MainWindow.Props.cs` / `MainWindow.Mcp.cs` / 工作区全部走门面；
  缺失时 `OfflineAndroidWorkspace` 降级。宿主不再引用 QRCoder（由包自带）。
- 打包：`ArchPacks.targets` 与 `pack-arch.ps1` 加入 android；`ReferenceOutputAssembly="false"`。
- 验证：0 警告；UiSmoke **119**（「支持的架构」列出三个包）；HostSmoke PASS（三个包已注册 +
  全部安卓端口用例）；WebSmoke PASS；Python 26/26；`publish` 根目录 **0 个**包 dll，
  `plugins/` 三个包齐全；`qscope.arch.android-1.0.0.zip` 5 项、含 QRCoder、无 SDK。

**已完成（2026-11-07 第二十轮）：功能包安装 / 卸载**

- `ArchitectureInstaller`：zip → `plugins/<id>/`。解压前逐条校验路径（拒绝绝对路径与 `..`），
  先解到 `.staging-*` 并走完整清单校验，通过后才替换目标目录；替换失败回滚；卸载只允许删
  `plugins/` 下带 `arch.json` 的目录。
- 「支持的架构」窗口加「安装功能包…」「打开插件目录」；磁盘包卡片加「卸载…」（危险操作二次确认）。
  装卸后调用 `ArchitectureRegistry.Reload()`，并提示重启生效（引擎在窗口构造时创建）。
- 移除窗口里过期的「安卓暂由主壳内置」说明。
- HostSmoke 新增 8 条安装器用例（合法/覆盖/apiVersion 不符/zip slip/卸载/非法 id/不存在）；
  UiSmoke **120**（+1：安装入口与三个卸载按钮）。
- 验证：0 警告；HostSmoke PASS；UiSmoke 120；WebSmoke PASS；Python 26/26。

**已完成（2026-11-07 第二十一轮）：安卓布局索引增量更新**

- `AndroidLayoutIndex` 增加磁盘缓存：按「路径 + 修改时间 + 大小」判定，未改动的布局文件
  直接复用上次的 id/行号，不重新读文件；缓存放
  `%LOCALAPPDATA%\QScope\layout-index\<工程哈希>.json`，不污染工程目录。
- 新增 `ParsedFiles` / `ReusedFiles` 两个诊断字段，打开工程时会提示「复用 N 个未改动文件」。
- **修掉一个真实隐患**：改属性会写 XML，行号整体位移；原索引仍在内存里，下一次改属性会按旧行号
  写错位置。现在对话框关闭后立即 `BuildIndex`——有缓存后只重解析刚改的那一个文件，成本可忽略。
- HostSmoke 新增 5 条用例：二次构建全复用、复用后仍能查 id、只重解析改动文件、
  改动后结果正确、行号随内容重算（不沿用缓存）。
- 验证：0 警告；HostSmoke PASS；UiSmoke 120；WebSmoke PASS；Python 26/26。

**已完成（2026-11-07 第二十二轮）：安卓画面刷新与标注一致性**

- **修一个真实缺陷**：「改属性」按钮的回调是表达式体（`=> _android.ShowPropsDialog(...);`），
  上一轮加的重建索引代码落在了 lambda **外面**，只在渲染属性面板时执行一次。改为块体，
  索引重建与自动重抓都回到点击回调里。
- 属性窗口关闭后自动重抓一次（带当前节点 id 保留选中）：改属性可能触发"重新构建 + 安装"，
  设备界面已经变了，树、截图、标注必须一起更新，不再要求用户手动「刷新」。
- 树里选中被清空时（过滤/重抓丢了节点），真机画面上的标注框一并隐藏。
- 菜单重连设备后总是重抓（原来只在树为空时抓，换设备会留着上一台设备的树）。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS；WebSmoke PASS；Python 26/26。

**已完成（2026-11-07 第二十三轮）：MCP 工具按功能包裁剪**

- `agent/mcp_server.py` 增加功能包感知：扫 `plugins/*/arch.json`（`QSCOPE_PLUGINS_DIR` 可覆盖，
  便携布局有回退路径），`TOOL_REQUIRES` 登记工具对包的依赖。
- 安卓包不在时：`android_grab` / `get_android_tree` 不出现在 `tools/list`；
  直接调用返回"需要功能包、当前未安装"的可读错误。基础工具始终可用。
- 新增 `tests/test_mcp_tools_trim.py`（8 项，含空目录与装包两种情况）；
  `tests/run_all.py` 从 26 项变 **27 项**。
- **未做**：包自带 MCP 工具（声明 + 执行）。需要 `mcp.json`、`IMcpCommandHandler`、
  命令通道分发三步，设计写在 `docs/module-map.md` 第 7 节。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS；WebSmoke PASS；Python 27/27。

**已完成（2026-11-07 第二十四轮）：包自带 MCP 工具（声明 + 路由 + 执行）**

- SDK 新增 `IMcpCommandHandler`（`CanHandle` / `Handle(argsJson)`），契约 → **v7**，三个 `arch.json` 同步。
- 包根 `mcp.json` 声明工具；服务端合并进 `tools/list`（去重），随包安装/卸载自动出现/消失。
- 执行走现有命令通道：服务端 `_send_command(工具名, args)` → 主壳 switch 默认分支
  `ArchitectureRegistry.HandleMcpTool` → 认领该工具的包。主壳仍不认识具体工具名。
- 安卓包首个实现：`android_tap`（按 get_android_tree 的 id 或 x/y 坐标点击），
  与 `android_grab` / `get_android_tree` 一起受包存在性裁剪。
- 打包：`ArchPacks.targets` 与 `pack-arch.ps1` 复制 `mcp.json`；发布目录与 zip 均已验证。
- 测试：Python 用例 10 项（空包/装包/包工具出现/命令通道路由）；HostSmoke +3 条分发断言。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS；WebSmoke PASS；Python **27/27**；三个 zip api 7。

**已完成（2026-11-07 第二十五轮）：功能包改用 `.qs` 扩展名**

- 打包脚本产出 `dist/qscope.arch.<id>-<version>.qs`（本质 zip）；`Compress-Archive` 只认 `.zip`，
  所以先压成临时 zip 再改名，不引入第三方压缩库。同名 `.qs.sha256` 一起生成。
- 安装器/文件选择器接受 `.qs`，同时保留 `.zip` 兼容；安装逻辑未变（按内容校验，不看后缀）。
- 文档同步；HostSmoke 的安装器用例改用 `.qs` 文件，8 条全过。
- 实测三个包：html 16 项、pyqt 4 项、android 6 项（含 `mcp.json`），均 api 7。
- 验证：0 警告；HostSmoke PASS；UiSmoke 120；WebSmoke PASS；Python 27/27。

**已完成（2026-11-07 第二十六轮）：远端功能包（目录页方案，无哈希）**

- `PackUpdates`：拉 NAS `packs/` 目录页（`.index.php` 与裸路径都试），按文件名
  `qscope.arch.<id>-<版本>.qs` 识别；同 id 取最高版本；忽略 `.exe` 与 `.qs.sha256`。
  与软件更新共用下载根与自签证书策略。
- 「支持的架构」新增「检查远程更新…」→ `RemotePacksDialog`：逐包显示
  「安装 / 更新 / 已是最新」，点击后下载到 `%TEMP%\QScopePacks` 再走现有安装器
  （apiVersion / minShellVersion / 入口程序集仍校验），装完提示重启。
- 按用户要求**不做哈希校验**：`pack-arch.ps1` 不再生成 `.sha256`，本地旧文件已清。
  当前信任边界 = HTTPS + 清单校验；NAS 上已上传的 `.qs.sha256` 可删（解析会忽略）。
- 实测 NAS 目录返回 200、三个包可读；HostSmoke 新增 5 条解析用例。
- 验证：0 警告；HostSmoke PASS；UiSmoke 120；WebSmoke PASS；Python 27/27。

**已完成（2026-11-07 第二十七轮）：卡片式包管理 + 卸载修复**

- **修「卸载不了」**：包程序集由当前进程 `Assembly.LoadFrom` 加载，Windows 下 `Directory.Delete`
  必然失败。现在卸载先尝试删除；失败则写 `.disabled` 标记（目录改名同样会被占用阻止，
  实测确认），扫描器跳过该目录、窗口立即消失；下次启动 `ArchitectureRegistry.Load` 先
  `PurgePending` 清理。HostSmoke 用「打开的文件句柄」模拟占用，覆盖降级与清理两条路径。
- 「支持的架构」改为 **一行两张卡片**：徽标 / 名称版本 / id / 接口与最低主壳 / 依赖数，
  动作全部在卡片上（卸载…、安装 / 更新 x.y.z / 已是最新）。
- 删除顶部「安装功能包…」本地文件入口；顶部只留「刷新」「打开插件目录」。
  远端检查随窗口打开自动执行，也可点「刷新」重试。
- 安装/更新：卡片按钮 → 下载到 `%TEMP%\QScopePacks` → 现有安装器（apiVersion /
  minShellVersion / 入口程序集校验）→ 提示重启。
- 验证：0 警告；UiSmoke 120（断言卡片有卸载、无本地安装按钮）；HostSmoke PASS（+3 条
  占用卸载/清理用例）；WebSmoke PASS；Python 27/27。

**已完成（2026-11-07 第二十八轮）：卡片清理与卸载可见性**

- 去掉「未加载的包（plugins\）」区块与远端地址 / 数量状态行（用户要求不暴露）。
- 远端未安装的包：灰色「远程」徽标、只显示短名（安卓 / 网页 / 桌面（PyQt））、
  不再显示完整 id 与「已是最新」，按钮为「拉取」；已安装但远端同版本才显示「已是最新」。
- 卸载成功后**窗口不关闭**：按钮变「已卸载」、卡片提示「重启 QScope 后清理」、远端按钮隐藏。
- 查清「卸载后重启又回来」：卸载本身成功（目录已改名 `.trash-*`），用户看到的"回来"是
  远端灰色卡片；同时 QScope 进程（12:50 启动）一直未退出，单实例把"重启"转回了老进程，
  `.trash` 自然没人清理。真正的进程重启后 `PurgePending` 会删掉它。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS（含占用卸载 / 清理用例）；WebSmoke PASS；Python 27/27。

**已完成（2026-11-07 第二十九轮）：卸载墓碑，解决重启又回来**

- 真因：不是删除失败，而是**开发态构建**每次都由 `ArchPacks.targets` 把包重新拷回
  `plugins/<id>/`。现场证据：目录 mtime 13:03、内部文件仍是 11:47，说明整目录被重新复制。
- 新增墓碑 `plugins/.uninstalled-<id>`：卸载成功（删除 / 改名 / 标记任一分支）就写入；
  扫描器按目录名跳过；重新安装（本地或远端）清除墓碑。构建复制回来的包也保持"已卸载"。
- HostSmoke 新增 2 条：构建拷回的包仍被忽略、重新安装清除墓碑。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS；WebSmoke PASS；Python 27/27。

**已完成（2026-11-07 第三十轮）：关闭按钮与焦点虚线**

- 关闭按钮改用空模板（Border + ContentPresenter），始终透明底；悬浮/按下只把 ✕ 变红，
  不再出现系统浅蓝方块。`ModalShell.CloseButton()` 统一给所有自绘窗口用。
- 全局关闭键盘焦点虚线：`App` 静态构造里把 `FocusVisualStyle` 的默认值覆盖为 null，
  覆盖代码里临时创建、没套样式的控件；原有样式里的 null 保留。
- 未拉取的远端卡片：徽标文字改成正常架构名（安卓 / HTML / PyQt），只把底色置灰，
  不再写"远程"。
- 验证：0 警告；UiSmoke 120（截图宽度修正为 620，能拍到关闭按钮）；HostSmoke PASS；
  WebSmoke PASS；Python 27/27；应用实机启动无异常。

**已完成（2026-11-07 第三十一轮）：架构名称与徽标统一英文**

- 三个包的清单 `name` / `badge` 改为 Android / Web / PyQt（版本升到 1.0.1，便于远端识别更新）。
- 工程库卡片徽章触发器原来按文字 "安卓" 匹配，同步改成 "Android"，否则底色会退回 PyQt 的玫红。
- ProjectMatch 的显示名、`ProjectCard` 兜底、远端卡片短名与徽标全部改英文；中文只保留在说明文字里。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS；WebSmoke PASS；Python 27/27；
  三个 `.qs` 重打为 1.0.1，旧 1.0.0 已删。

**已完成（2026-11-07 第三十二轮）：按钮语义色**

- 新增 `SolidBtn`（纯色底 + 悬浮/按下改不透明度）与 `DangerBtn`（红）、`BlueBtn`（蓝）。
- 卡片「卸载…」用红色；「拉取 / 更新」用蓝色；「已是最新」保持中性灰按钮；卸载完成后按钮切回中性样式。
- 验证：0 警告；UiSmoke 120（截图中卸载已变红）；HostSmoke PASS；WebSmoke PASS；Python 27/27。

**已完成（2026-11-07 第三十三轮）：依赖归位（WebView2 / Python 探针）**

- WebView2 与 System.Drawing.Common 移入 HTML 包：契约 v8 增加 `View` / `IsBrowserReady` /
  `SetZoom` / `ApplyDeviceMetricsAsync`，`EngineUi` 去掉 `Browser`；宿主不再引用 WebView2，
  发布根目录与 `runtimes` 已无 WebView2 文件（实测）。
- Python 探针（`sitecustomize.py` + `qscope_probe`）移入 PyQt 包 `agent/`；
  `AgentLocator` 拆成探针 / MCP / 设计库三个入口（包内优先），宿主 `agent/` 只留 `mcp_server.py`。
- 打包：`ArchPacks.targets` 与 `pack-arch.ps1` 给 PyQt 包补探针；宿主发布脚本移除探针并校验包内文件。
- 包版本 1.0.2 / api 8：html 902KB（含 WebView2）、pyqt 96KB（含探针）、android 178KB。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS；WebSmoke PASS；ViewportSmoke PASS；Python 27/27；
  publish 根目录无 WebView2、HTML 包自带 6 个 WebView2 文件。

**已完成（2026-11-07 第三十四轮）：design-md 变可选资源**

- design-md 不再放宿主 `agent\`：发布时移动到 `plugins\qscope.design-md\design-md`，
  宿主 agent 只剩 `mcp_server.py`（约 48KB）。
- `AgentLocator.LocateDesignDir` 与 MCP 的 `_find_design_lib` 都改为「plugins 资源包优先、agent 回退」；
  缺库时设计工具给出“未安装”的明确提示，不影响其它功能。
- 另出 `dist\qscope.design-md-1.0.0.zip`（748KB），解压到 `plugins\qscope.design-md\` 即可恢复。
- HostSmoke 新增“设计库优先从 plugins 定位”用例。
- 验证：0 警告；UiSmoke 120；HostSmoke PASS；WebSmoke PASS；ViewportSmoke PASS；Python 27/27。

**已完成（2026-11-07 第三十五轮）：契约 v9（为 WPF 探针铺路）**

- `ProbeLaunchContext`（WorkDir/Entry/AgentDir/RuntimePath/DataDir/…）+ `IProbeSession.Start(ctx)` 默认实现；
  启动签名不再绑死 python.exe。
- `IProbeEngineProvider.RequiresPythonRuntime`（默认 true）与注册表 `RequiresPythonRuntime(kind)` /
  `DisplayNameFor(kind)`：主壳据此决定解释器栏、python 校验、模式标签；PyQt 行为不变。
- 主壳：非 Python 探针跳过 PyQt 依赖自检/语法检查；入口默认值按 kind；启动走 ctx。
- 三个包 api 9 / 1.0.3 重打；UiSmoke 文案同步 v9。
- 验证：0 警告；HostSmoke PASS；UiSmoke 120；WebSmoke PASS；ViewportSmoke PASS；Python 27/27。

**下一步**

1. 重跑 `start.bat publish` / `build_installer.ps1`（含 VERSION 拷贝修复），刷新 `dist\QScope` 与安装包。
2. NAS 上传 1.0.2 三个包；实机验证卸载与远程更新。
3. 可选：安装器组件选择（只装所需架构）；安卓 MCP 快照增量。

