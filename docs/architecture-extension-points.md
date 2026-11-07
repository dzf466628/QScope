# 架构扩展点（端口清单）

> 目的：主壳不认识 PyQt / 网页 / 安卓 的具体类型，只认下面这些接口。
> **新增一个架构 = 加一个功能包 + 在注册表加一行**，不改主壳的分支。
> 每加/改一个端口，就把 `ArchitectureApi.Version` +1，并同步发新包。

---

## 一、端口一览

| 端口 | 位置 | 作用 | 谁实现 |
|---|---|---|---|
| `IArchitectureDescriptor` | `sdk/.../Contracts/ArchitectureContracts.cs` | "我是谁"：清单 + 分型器。只实现这一层，工程库就能认出这个架构 | 每个功能包 |
| `IProjectProbe` | 同上 | "我认领哪些文件夹"：`Priority` + `Detect(folder)` → `ProjectMatch(Kind, Entry, DisplayName)` | 每个功能包 |
| `IProbeEngineProvider` | 同上 | 提供探针引擎（`CreateProbeSession()`）。主壳在窗口构造时取一次，跨工程复用 | PyQt 功能包 |
| `IWebEngineProvider` | 同上 | 提供网页引擎（`CreateWebController(host, EngineUi)`）；浏览器由包创建，宿主只挂 `IWebModeController.View` | HTML 功能包 |
| `IAndroidWorkspace` / `IAndroidEngineProvider` | 同上 | 安卓门面：连接状态、树、命中测试、点击、布局索引、截图、触摸拾取、MCP 快照、对话框入口 | Android 功能包 |
| `IMcpCommandHandler` | `sdk/.../Contracts/IMcpCommandHandler.cs` | 包自带 MCP 工具的执行入口：工具声明在包的 `mcp.json`，调用经命令通道转到主壳再分发给包 | 需要扩 MCP 面的功能包 |
| `EngineUi` | 同上 | 主壳交给引擎的 UI 引用：Owner / Tree / PropsScroll / PropsPanel（浏览器由包自建，见 `IWebModeController.View`） | 主壳 |
| `IHostServices` | 同上 | 主壳给功能包的能力：控件树、属性面板、弹窗、取色、MCP 快照、历史回写、用户设置代理 | 主壳 `MainWindow` |
| `IProbeSession` | `sdk/.../Services/IProbeSession.cs` | 探针会话契约：Start/Stop/SendCommand/事件/缩略图。主壳只认接口，实现由 PyQt 包提供（反射创建） | PyQt 功能包 |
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
| `name` | 设置页展示名 | `桌面（PyQt）` |
| `version` | 包版本（与主壳 `VERSION` 无关，可独立发版） | `1.0.0` |
| `apiVersion` | **必须等于** `ArchitectureApi.Version` | `8` |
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
    Microsoft.Web.WebView2.*.dll
    runtimes/...
  qscope.arch.pyqt/
    arch.json
    QScope.Arch.PyQt.dll
    QScope.Arch.PyQt.deps.json
```

- 开发态由 `build/ArchPacks.targets` 在**构建后与发布后**各复制一份（宿主与 UiSmoke 已导入）；
  `QScope.Sdk.*` 与 `*.pdb` 不复制，规则与 `pack-arch.ps1` 一致。
- `arch.json` **不要**设成 `CopyToOutputDirectory`：多个包同名，会在宿主 publish 时撞同一相对路径
  （NETSDK1152）。它只作嵌入资源，磁盘布局由 targets / 打包脚本从源码目录复制。
- `QScope.Sdk.dll` 永远不进包：由主壳提供，两份会导致契约类型身份不一致。
- 扫描器读 `plugins/*/arch.json`；P3 的加载器按清单里的 `assembly` 反射创建。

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

**优先级语义**：数字大的先问。当前 `PyQt=40` > `Html=30` > 安卓兜底（还没成包）。
同一个目录既有 `main.py` 又有 `index.html` 时按 PyQt 算——这是历史行为，拆包不能变。

---

## 四、新增一个架构包（检查表）

1. **建工程**：`plugins/QScope.Arch.X/QScope.Arch.X.csproj`
   - `net8.0-windows`，`ImplicitUsings`、`Nullable` 开；需要 WPF 就 `UseWPF=true`
   - `ProjectReference` → `sdk/QScope.Sdk/QScope.Sdk.csproj`
   - `<Using Include="QScope.Sdk" />`
2. **写清单** `arch.json`：`apiVersion` 必须等于当前契约版本；`dependencies` 里写 `qscope.sdk / shell`。
3. **csproj 带上清单**：
   ```xml
   <None Include="arch.json" CopyToOutputDirectory="PreserveNewest" />
   <EmbeddedResource Include="arch.json" LogicalName="QScope.Arch.X.arch.json" />
   ```
   嵌入是为了让包**自报 id/版本**（同一份文件，不手抄）。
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

---

## 五、现状与 P3 的差别

| 环节 | 现在（P2） | P3 |
|---|---|---|
| 注册 | 内置为空；两个包全部来自 `plugins/*/arch.json` + 反射创建 | 同上 |
| 查看 | 工具 → **支持的架构…**（注册表 + 未加载包原因，只读，`Views/ArchitecturesDialog.cs`） | 列表 + 安装 / 卸载 / 更新 |
| 加载失败 | 单包隔离：清单不合法 / 缺程序集 / 无实现类 → 进 `Rejected`，不影响其它包；`MissingReason(kind)` 把原因带到打开工程的提示里 | 同上 + 日志 |
| 会话（PyQt/网页） | 主壳只依赖 `IProbeSession` / `IWebModeController`；由能力接口（`IProbeEngineProvider` / `IWebEngineProvider`）在窗口构造时创建，缺失时降级为空实现 | 安装/卸载 UI |
| 卸载（任一并） | 「支持的架构」→ 卡片「卸载…」→ `ArchitectureInstaller.Uninstall`；只删 `plugins/` 下带 `arch.json` 的目录 | 入口自动隐藏 + 提示 |
| 安装 | 「支持的架构」→「安装功能包…」选 `.qs`；或「检查远程更新…」从 NAS 的 packs 目录逐包安装/更新 | 更强校验（清单/签名） |

相关文档：`docs/plugin-architecture-plan.md`（决策与实施记录）、`docs/optimization-backlog.md`（OPT-060）。
