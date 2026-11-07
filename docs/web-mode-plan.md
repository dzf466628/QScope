# QScope 网页工程模式 · 实施计划

> **状态：P1 与 P2 已完成并验证通过**（WebSmoke 断言全过、主壳 0 警告 0 错误）。  
> **模式合并（当前形态）**：网页模式不再是独立窗口，也不是第二套面板——**始终只有一个工程、
> 一棵控件树、一个属性面板、一套工具栏**：「选择工程」自动分型（main.py → PyQt 注入；
> index.html 等网页入口 → 网页模式），树与属性面板仅切换数据源/模板（WebModeController
> 驱动同一批 UI），**内嵌自有浏览器固定显示在窗口最右侧一列**。原 `WebStudioWindow` 已删除。  
> P2 实现为「HtmlLocator 轻量定位器 + WebPatcher 补丁器 + WebPatchDialog 预览窗」，  
> 含写前校验与编码保持。环境经验：无 GPU 合成的会话需为 WebView2 追加  
> `--use-angle=swiftshader --disable-gpu --disable-gpu-sandbox`；用户桌面无需此参数。
>
> **P2 实施调整（与原计划的差异，以本说明为准）**：
> 1. 未采用 CDP `CSS.getMatchedStylesForNode` 路线，而是与 HTML 回写共用轻量文本定位器
>    （CssPatcher 解析工程内 .css 规则 + 元素树模拟选择器命中）。
> 2. CSS 回写为**安全子集**：仅当某属性恰好存在一条「可判定选择器、唯一命中该元素」
>    的规则时写 CSS 文件（追加/替换声明，层叠保证覆盖块内简写）；多命中、通配 reset
>    规则（`* {}`）、含组合器/伪类的选择器一律回退为 HTML 内联 style。这样保证
>    「改一个元素不会误伤共享同类/同标签的其他元素」。
> 3. HTML 回写主路径不变：内联已有属性合并、无内联则新增 style 属性、文本整块替换。

> 目标：QScope 从「PyQt 专用探测器」升级为「PyQt + 网页工程双模式探测器」。  
> 网页模式体验与现有 PyQt 模式完全对称：选工程 → 内置浏览器打开 → 探测 DOM 树 →  
> 点树/拾取定位 → 实时改样式文字 → 回写 HTML/CSS 源码。
>
> 核心组织原则：**全部新起文件，老文件零膨胀**（现有 MainWindow.xaml.cs 已 2300+ 行，  
> 不再往里加逻辑）。

---

## 一、总体架构

```
┌────────────────────────── QScope 主壳（WPF/.NET 8） ──────────────────────────┐
│                                                                              │
│   MainWindow（现有，仅加一个入口按钮）                                          │
│       │  点击「网页工程」                                                      │
│       ▼                                                                      │
│   WebStudioWindow（全新独立窗口，Web/ 目录）                                   │
│       ├─ 工具栏：选工程 / 打开 / 刷新 / 拾取 / 保存回写                          │
│       ├─ 左栏：DOM 树（标签/id/class/尺寸）                                     │
│       ├─ 中栏：WebView2 内嵌浏览器（自有实例，独立数据目录，不出现在桌面）          │
│       └─ 右栏：属性面板（文本 / 颜色 / 字号 / 间距 / 盒模型）                     │
│                    │                                                          │
│                    ▼  WebMessage 双向桥（进程内，无端口）                        │
│   WebView2 实例                                                               │
│       ├─ 虚拟域名映射：工程目录 → https://qscope.app/（免自建 HTTP 服务器）       │
│       ├─ 注入 probe.js：DOM 枚举 / 拾取高亮 / 实时改                            │
│       └─ CDP（DevTools 协议）：样式规则来源定位（file:line），回写用              │
└──────────────────────────────────────────────────────────────────────────────┘
```

## 二、文件组织（全部新文件）

### 新增（现位于 `plugins/QScope.Arch.Html/`）

> 这一节记录设计时的位置。P2 起 `WebBridge` / `WebModeController` / `WebPatcher` 等已全部迁入
> 功能包，主壳不再有 `Web/` 目录。

| 文件                             | 职责                                                                 | 预估规模   |
| ------------------------------ | ------------------------------------------------------------------ | ------ |
| `WebStudioWindow.xaml` / `.cs` | （历史设计，已退役）现为 `WebModePanel.xaml/.cs`：嵌入主窗口的面板，浏览器在最右一列          | ~700 行 |
| `WebBridge.cs`                 | WebView2 生命周期与通信桥：初始化（独立 UserDataFolder）、虚拟域名映射、脚本注入、消息收发、CDP 调用封装 | ~400 行 |
| `WebNode.cs`                   | 网页节点数据模型（独立于 UiNode，专注 CSS 语义）                                     | ~120 行 |
| `WebTreeMerge.cs`              | 树增量合并渲染器（从 MainWindow 的合并思路移植的独立简化版）                               | ~150 行 |
| `WebPatcher.cs`（P2）            | HTML/CSS 回写：元素定位、补丁生成、差异数据、写盘校验                                    | ~500 行 |
| `CssPatcher.cs`（P2）            | CSS 规则解析 + 选择器模拟命中（安全子集判定），供样式属性分流写 CSS 或回退内联                    | ~350 行 |
| `inject/probe.js`              | 注入页面的探测脚本：DOM 枚举（SVG 子树折叠、节点数上限）、拾取高亮、点击拦截、实时改样式/文本、元素寻径     | ~430 行 |

### 主壳改动（仅 3 处，各几行）

| 文件                   | 改动                                                        |
| -------------------- | --------------------------------------------------------- |
| `QScope.Host.csproj` | 加 NuGet 引用 `Microsoft.Web.WebView2`（+ P2 阶段 `AngleSharp`） |
| `MainWindow.xaml`    | 顶部工具栏加一个「网页工程」按钮（几行）                                      |
| `MainWindow.xaml.cs` | 一个 Click 处理器：`new WebStudioWindow().Show()`（几行）           |

现有 PyQt 模式的所有文件（探针、ProbeSession、属性面板等）**一行不动**。

## 三、P1 — 核心链路（探测 + 实时修改）

1. **依赖与骨架**：csproj 加 WebView2 包；WebStudioWindow 三栏布局 + 工具栏（选工程/打开/刷新/拾取）。
2. **浏览器桥**（WebBridge）：`CoreWebView2Environment.CreateAsync` 指定 `%APPDATA%\QScope\webview` 独立数据目录；`SetVirtualHostNameToFolderMapping("qscope.app", 工程目录, Allow)`；加载 `index.html`（自动探测入口：index.html / default.html）。
3. **探测脚本**（probe.js）：遍历 DOM 生成树 JSON——标签→cls、id/class→标识、直接文本→name、`getBoundingClientRect`→几何、`getComputedStyle`→字体/颜色/背景；过滤 script/style/meta/link，SVG 子树折叠为叶子，深度上限保护。
4. **树渲染**：WebStudioWindow 左侧渲染 DOM 树（增量合并移植版），支持搜索过滤高亮标签。
5. **拾取链路**：probe.js 内 mousemove 绘制描边高亮（overlay div，不进 DOM 语义）、click 捕获阶段拦截业务点击 → postMessage 元素路径 → 宿主选中树节点；反向联动（点树 → 页面滚动定位 + 描边 + 迷你截图）。
6. **属性面板 + 实时改**：文本、颜色、字号、字体、margin/padding/宽高，编辑即 `element.style.setProperty` 生效；同时记录"改动来源"为 P2 回写准备。
7. **独立联调**：新建 demo 网页工程（多元素、内联样式、类样式）跑通全链路；PyQt 模式回归不受影响（零改动）。

## 四、P2 — 源码回写

1. **技术预验证（风险点前置）**：验证 HTML 元素 → 源码位置的定位能力（AngleSharp `SourceReference` 路线）；不通则启用降级策略（见第七节）。
2. **CSS 规则回写（主路径，把握最高）**：CDP `CSS.getMatchedStylesForNode` 返回每条生效规则的**文件 + 行号**；改类样式时直接对 CSS 文件生成文本补丁（复用现有"按字节处理 / 差异预览 / 写前校验"的方法论，重新实现为独立 WebPatcher）。
3. **HTML 回写**：内联样式/文本改动 → 在 HTML 源码中定位元素（运行时元素与源码解析共用同一 CSS 路径寻径）→ 生成补丁。
4. **回写交互**：差异预览窗（网页版独立实现）→ 确认 → 落盘；无法安全定位的改动进入 skipped 提示列表（不静默）。

## 五、关键技术选型与理由

| 选型             | 理由                                                        |
| -------------- | --------------------------------------------------------- |
| WebView2（内嵌）   | 环境已验证（运行时已装）；渲染与 Edge 同源保证预览一致性；独立实例与用户 Edge 完全隔离；不弹出外部窗口 |
| 虚拟域名映射         | 官方为本地工程方案设计，免自建 HTTP 服务器，CORS/ES Module/相对路径全部正常          |
| CDP 协议         | WebView2 原生支持；样式来源（file:line）是 CSS 回写的精确定位来源              |
| WebMessage 桥   | 进程内直连，无端口无权限问题，双向联动零延迟                                    |
| AngleSharp（P2） | HTML 源码解析 + SourceReference 位置信息（唯一需前置验证的依赖）              |

## 六、风险与降级矩阵

| 风险                       | 概率   | 降级策略                                         |
| ------------------------ | ---- | -------------------------------------------- |
| HTML 元素→源码定位不精确（重复结构）    | 中    | 唯一 id/class 优先；多候选时提示"无法自动定位，需手动"；CSS 回写不受影响 |
| 框架工程（Vue/React）源码是模板/JSX | 确定存在 | 探测/实时改全可用；回写明确提示不支持（与现有 PyQt skipped 体验一致）   |
| 运行时 DOM 与源码不一致（JS 动态生成）  | 中    | 定位失败走提示；已定位的静态部分正常回写                         |
| WebView2 运行时不存在的机器       | 低    | 启动检测 + 引导安装提示（本机已装）                          |
| 超大页面 DOM 规模              | 低    | 深度上限 + 类型过滤 + 节点数截断提示                        |

## 七、验证方式

- 自建 demo 网页工程（静态 HTML + 外链 CSS + 内联样式 + 重复元素），覆盖：枚举/拾取/实时改/CSS 回写/HTML 回写/冲突校验。
- 与 PyQt 模式互不影响：改动后跑一遍现有 18 项回归 + e2e。
- 每阶段结束执行 `dotnet build` 0 警告 0 错误基线。

## 八、第一版明确不做（避免范围失控）

- 框架（React/Vue）源码级回写；
- 接入用户外部浏览器（CDP 远程端口）；
- 网页设计器级全属性覆盖（动画/复杂选择器/媒体查询编辑）；
- 多标签页/多页面同时探测。
