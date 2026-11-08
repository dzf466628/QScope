# QScope 长期优化清单

> **用途**：跨会话、跨轮次的待办池。想到什么就追加一条，不用等排期；
> 每条独立自洽，随时可以单独开工。
>
> **维护约定**（尽量遵守，省得以后翻旧账）：
> 1. **编号只增不改**：新条目用下一个可用编号追加，已完成/已否决的条目**保留不删**
>    （编号是提交信息和对话里的引用锚点，删了就断链）。
> 2. **状态**：`待定`（方案没拍板）/ `待做`（方案清楚、等排期）/ `进行中` / `已完成` / `已否决`。
> 3. **每条尽量写全四样**：动机（现在具体哪里难受）、方案要点、验收方式、待定问题。
>    没想清楚的条目就明确写"未想清楚"，别假装完整。
> 4. **完成时**把状态改成 `已完成` 并附提交号，不重写正文。

## 索引

| 编号 | 主题 | 范围 | 优先级 | 状态 |
|------|------|------|--------|------|
| OPT-001 | 元素分类驱动的属性面板 | 两模式 UI 架构 | 高 | **已完成（第 1–4 步；2026-11-03 核实，仅剩 PyQt 面板「摆放」整理）** |
| OPT-002 | 网页模式「文字对齐」编辑器 | 网页属性面板 | 中 | **已完成（`e364a2a`）** |
| OPT-003 | 单步撤销（Ctrl+Z） | 网页模式 | 中 | **已完成（`34c22a4`）** |
| OPT-004 | 字体选择框宽度策略 | 网页属性面板 | 低 | 待定（需你看一眼实物再定） |
| OPT-005 | 探针残留进程清理 | PyQt 探针 | 低 | **已完成（`3ff491f`）** |
| OPT-006 | 类别用于树图标与过滤 | 两模式树 | 低 | **已完成（`abfbef3`；2026-10-20 补齐断言与展开行为）** |
| OPT-007 | PyQt 模式单步撤销 | PyQt 模式 | 中 | **已完成（`079fa21`）** |
| OPT-008 | 构建闸门：解决方案级编译纳入提交前检查 | 工程卫生 | 高 | **已完成（本次体检修复）** |
| OPT-009 | 菜单项（QAction）枚举 | PyQt 探针 | 中 | **已完成（2026-10-20）** |
| OPT-010 | 浮层快照（菜单/提示关闭后仍可查） | PyQt 探针 | 中 | **已完成（2026-10-20）** |
| OPT-011 | 自绘弹窗替换系统 MessageBox（含崩溃限流） | 宿主 UI | 高 | **已完成（2026-10-20）** |
| OPT-012 | 数据项枚举（列表行 / 表格单元格 / 下拉选项 / 页签 / 表头段） | PyQt 探针 | 高 | **已完成（2026-10-26）** |
| OPT-013 | 控件文本取值与角色覆盖（MRO 兜底 + 只读/可写标记） | PyQt 探针 | 高 | **已完成（2026-10-26）** |
| OPT-014 | 网页表单/媒体状态位（disabled / value / checked / src / 破图） | 网页模式 | 中 | **已完成（2026-10-26）** |
| OPT-015 | 回归可靠性：脚本退出码 + 孤儿回归入口 | 工程卫生 | 高 | **已完成（2026-10-26）** |
| OPT-016 | 网页 Shadow DOM / iframe 内容枚举 | 网页模式 | 中 | **已完成（2026-10-27）** |
| OPT-017 | 全功能离屏检查（57 项断言 + 35 张截图） | 工程卫生 | 高 | **已完成（2026-10-26）** |
| OPT-018 | 窗口与属性面板密度（低频段折叠 + 尺寸夹取） | 宿主 UI | 高 | **已完成（2026-10-26）** |
| OPT-019 | 空兜底段不显示 + 返回/放弃入口挪进图标栏 | 宿主 UI | 高 | **已完成（2026-10-26）** |
| OPT-020 | 工程卡片缩略图圆角（Image → ImageBrush 背景） | 宿主 UI | 中 | **已完成（2026-10-26）** |
| OPT-021 | 去掉键盘聚焦虚线（FocusVisualStyle 逐类型置空） | 宿主 UI | 中 | **已完成（2026-10-26）** |
| OPT-022 | 全面检查 + 界面离屏检查落地为 tests/UiSmoke | 工程卫生 | 高 | **已完成（2026-10-26）** |
| OPT-023 | 菜单栏 + 关于/MCP/快捷键窗口（MCP 仅界面） | 宿主 UI | 高 | **已完成（2026-10-26）** |
| OPT-024 | 第二轮全面检查 + 数字框宽度修正 | 工程卫生 | 高 | **已完成（2026-10-26）** |
| OPT-025 | MCP 只读服务端（stdio 文件协议） | 宿主 UI | 高 | **已完成（2026-10-26）** |
| OPT-026 | htsj 遥测植入（脱敏/可关） | 宿主 UI | 高 | **已完成（2026-10-26）** |
| OPT-027 | 圆角编辑器（PyQt QSS + 网页 border-radius） | 探针+UI | 高 | **已完成（2026-10-26）** |
| OPT-028 | 属性编辑缺口清单（opacity/背景图/边框/复制样式…） | 探针+UI | 中 | **已完成（2026-11-03 关闭：多选批量、改名两项均否决）** |
| OPT-029 | 悬浮态（QSS :hover）与滚动条子控件样式编辑 | 探针+UI | 高 | **已完成（2026-10-26）** |
| OPT-030 | 网页模式状态样式（:hover 需 style 标签注入 + CSS 追加回写） | Web | 中 | **已完成（2026-10-27）** |
| OPT-031 | MCP 接入窗口给错启动命令（`QScope.exe --mcp` 从未实现） | 宿主 UI | 高 | **已完成（2026-10-27）** |
| OPT-032 | git 自动提交：默认关 + 只提交本次文件 + stderr 永不拼接 | 宿主 | 高 | **已完成（2026-10-27）** |
| OPT-033 | 残留进程匹配收紧（全局解释器不再算证据，防误杀同名入口） | 探针 | 高 | **已完成（2026-10-27）** |
| OPT-034 | APPLY 失败被伪装成"超时" + 备份目录同名碰撞 | 探针 | 高 | **已完成（2026-10-27）** |
| OPT-035 | MCP 命令通道会话令牌（防本机盲写 stop_app / save_patch） | 宿主+MCP | 中 | **已完成（2026-10-27）** |
| OPT-036 | 杂项：Ctrl+Z 抢搜索框 / 心跳 60s / 进程枚举死锁 / 编译警告 / README 基线 | 工程卫生 | 高 | **已完成（2026-10-27）** |
| OPT-037 | MCP screenshot 高 DPI 偏移（改走探针 grab） | 探针+MCP | 中 | **已完成（2026-10-27）** |
| OPT-038 | MCP 轮询每秒读一次 settings.json | 宿主 | 低 | **已完成（2026-10-27）** |
| OPT-039 | Web 模式只吃静态目录（dev server 工程加载失败） | Web | 中 | **已完成（2026-10-27）** |
| OPT-040 | CSS 注释/字符串里的 `}` 截断规则块 + 回写缺结构闸门 | Web | 中 | **已完成（2026-10-27）** |
| OPT-041 | CI 提交闸门（构建警告即失败 + 跑 Python 回归） | 工程卫生 | 高 | **已完成（2026-10-27）** |
| OPT-042 | 探针每次 dump 多做一趟全树遍历（`_collect_thin`） | 探针 | 低 | **已完成（2026-10-27）** |
| OPT-050 | 屏幕坐标 screenX/Y 把父容器偏移算了两次 | 探针 | 中 | **已完成（2026-10-27）** |
| OPT-051 | `PICKAT` 按坐标命中（拾取逻辑的自动化入口） | 探针 | 低 | **已完成（2026-10-27）** |
| OPT-043 | 静默 catch 的取值边界（立规矩 + 定点留痕） | 宿主 | 中 | **已完成（2026-10-27）** |
| OPT-044 | MainWindow 4349 行拆分（MCP 通道 / 回写预览 / Python 定位） | 宿主 | 高 | **已完成（2026-10-27）** |
| ~~pytest 入口~~ | 23 个脚本式测试迁 pytest | 测试 | 低 | **不做（2026-10-27 判断）** |
| OPT-045 | 网页属性缺口：opacity / z-index / cursor / 边框 / 背景图 | Web | 中 | **已完成（2026-10-27）** |
| OPT-046 | 日志每行一次全量重排（探测日志刷屏的目标程序时卡顿） | 宿主 | 中 | **已完成（2026-10-27）** |
| OPT-047 | MCP 快照导出/轮询失败全静默（用户无从反馈） | 宿主 | 中 | **已完成（2026-10-27）** |
| OPT-048 | 复制 / 粘贴样式（跨控件复用外观） | 探针+UI | 中 | **已完成（2026-10-27）** |
| OPT-049 | fg/bg 读写不同源（改完颜色面板跳回原色） | 探针 | 中 | **已完成（2026-10-27）** |
| OPT-059 | 附加到已在运行的目标进程（attach） | 宿主+探针 | — | **已否决（2026-11-03：只从本工具启动）** |
| OPT-060 | 架构插件化（PyQt / HTML 真插件 + 设置页）：计划见 `docs/plugin-architecture-plan.md` | 宿主+构建+分发 | 高 | **进行中（2026-11-06：P1 完成）** |
| OPT-061 | 安卓链路的三个遗留缺陷（随"安卓完全优化"一起处理） | 安卓 | 中 | 待做（2026-11-06 记录） |
| OPT-062 | WPF 两个测试项目长期不在解决方案内（顺带暴露 9 个编译错误） | 工程卫生 | 高 | **已完成（2026-11-08）** |
| OPT-064 | QPlainTextEdit / QTextEdit 的「文本」行能编辑但改不动（产品缺陷） | 探针 | 高 | **已完成（2026-11-08）** |
| OPT-065 | WebAcceptance 找的是搬走的 probe.js 路径，整套验收直接 exit 64 | 测试 | 高 | **已完成（2026-11-08）** |
| OPT-066 | acceptance_pyqt 三处脚本缺陷造成 3+1 个假红 | 测试 | 中 | **已完成（2026-11-08）** |
| OPT-067 | 非致命 WebView2 子进程退出被写成「浏览器进程崩溃」 | Web | 低 | **已否决（2026-11-08 澄清：产品文案没问题，是测试脚手架打印用词不准，已改）** |
| OPT-068 | CI 闸门加 `WebAcceptance`（防「验收工具自己坏死」） | 工程卫生 | 中 | **已完成（2026-11-08）** |
| OPT-069 | 测试临时目录只增不减（%TEMP% 累积 1.2GB） | 工程卫生 | 中 | **已完成（2026-11-08）** |
| OPT-070 | 干净发布的 dist 里网页模式必坏（WebView2Loader 找不到） | 发布链路 | **高** | **已完成（2026-11-08）** |

---

## OPT-001 元素分类驱动的属性面板

**动机**：属性面板现在是"把所有可能属性都摆出来 + 散落的条件开关"。

- PyQt 侧：`role`（`agent/qscope_probe/serializer.py` 的 `_ROLE_MAP`，27 项）**已经算出来了，
  却只当文本显示**，完全没用来组织面板。面板由 `hasFont` / `RichSegments` / `InLayout`
  等条件拼成 10 个分组，QLabel 带富文本时能堆到 30+ 行，滚动很长。
- 网页侧：一个分类都没有。`WebNode` 只有 `Tag / id / class / 文本 / 矩形 / 样式`，
  面板固定 4 组（元素 / 文字与颜色 / 盒模型 / 说明），唯一类型感知是 `CanHaveText(tag)`
  —— 所以 `<img>`、`<br>` 也会出现"字号 / 字体"行。

**方案形状**（关键判断：**不做互斥单标签**）

真实元素是混合体，单标签必然藏属性：

- 网页：`<a>` = 链接 + 文本；`<input type="color">` = 表单 + 颜色；`<div>` 有直接文本时
  既是容器又是文本；`<label>` = 表单 + 文本。
- PyQt：`QLabel` 带 pixmap = Label + 图片；`QPushButton` 带 icon = Button + 图片；
  `QTextEdit` 富文本 = TextArea + 富文本。

因此采用三层：

```
节点（网页 Tag / PyQt Cls+role+能力字段）
  → 统一特征层 traits（多标签：有文本 / 可设字体 / 是容器 / 含图片 / 可输入 / 有值 / 顶层窗口 / 自由几何）
  → 主导类别（单一，只用于排序 / 图标 / 默认展开哪一段）
  → 属性面板 = 通用段 + 类别专属段 + 高级兜底（默认折叠，保证没有属性变得够不到）
```

**统一类别表**（两模式共用一套词汇，是这套设计的核心资产）

| 统一类别 | 网页（按 tag / input type） | PyQt（按现有 role） |
|---|---|---|
| 文本 | h1–h6, p, span, strong, em, li, blockquote, td, label | Label, LCDNumber |
| 链接 | a | —（Qt 无对应） |
| 图片媒体 | img, picture, video, audio, svg, canvas, iframe | hasPixmap / hasIcon 的节点 |
| 按钮 | button, input[type=submit/button], [role=button] | Button, Radio, CheckBox |
| 输入表单 | input（非按钮类）, textarea, select, option | Input, TextArea, SpinBox, ComboBox, Slider, ScrollBar |
| 列表表格 | ul, ol, dl, table, thead, tbody, tr | List, Tree, Table |
| 容器布局 | div, section, article, header, footer, nav, main, aside, form | Panel, Group, Splitter, Tab, Page, ToolBar, StatusBar, Dock |
| 窗口根 | html, body | Window, Dialog, Menu |
| 进度指示 | progress, meter | Progress |

**各专属段的现有素材**（多数属性已经采集，只是没分类归位）

- 图片媒体：PyQt 已有 `pixmapPath` / `iconPath` / `scaledContents` / `pixmapSize` / `iconSize`；
  网页需要"替换图片 / object-fit"（新能力，非必需）。
- 输入表单：PyQt 已有 `value` / `placeholderText` / `enabled` / `checked` / `minimumSize` /
  `maximumSize`；网页有 `input[type]` 待上报（探针加一行）。
- 按钮：PyQt 已有 text / icon / enabled / checked；网页 = 文本 + 颜色。
- 容器布局：PyQt 已有子布局与控件级拉伸（现藏在"容器自身布局"组）。
- 文本：网页现有"文字与颜色"组 + 字体下拉；PyQt 现有"文字与字体" + "富文本片段"。

**落地路径**（可增量，每步可单独验证）

1. **只加纯逻辑层**：`ElementProfile`（traits）+ 两张映射表 + 段落表，**不动 UI**，
   先用单元测试钉住分类结果（"给 h1，断言段落清单含文本/字体、不含图片"）。
   契合本项目"纯逻辑链进 WebSmoke/HostSmoke"的既有习惯。
2. **只调顺序与折叠**（不删任何行）：专属段排前面、低频段折叠 —— 立刻变短，
   且零"藏属性"风险。
3. **再加专属段**：图片 / 表单 / 按钮等新段落，纯新增。
4. **可选**：树的类别图标 / 徽标、按类别过滤（见 OPT-006）。

**验收方式**

- 第 1 步：纯逻辑断言（分类结果、段落清单、混合元素多标签）。
- 第 2 步：现有 WebSmoke 98 项不回归；人工确认"面板变短但没有任何属性消失"。
- 第 3 步：新增段落各写一条断言 + 一次真实改值落盘验证。

**风险**

- 藏属性（最高风险）→ 靠"高级兜底段默认折叠但始终存在"兜住。
- 混合元素误分类 → 靠 traits 多标签 + 主导类别只决定排序来兜。
- 回归：`RenderPropsCore` 是被 98 项测试压着的核心路径，改动要分步、每步跑全量。
- 维护成本：两张映射表（网页 tag、PyQt class）需要跟着框架更新。

**待定问题（开工前必须拍板）**

1. 面板形状：接受“通用 + 专属 + 高级兜底（不互斥）”，还是坚持“一类一块、其余完全不显示”？
   （建议前者）
2. 先做哪个模式？建议先 PyQt（`role` 现成，改动最小、效果最直观）；
   网页需顺带给探针加 `input[type]` 上报。
3. 类别清单就用上表 9 类，还是要增删（拆出“表格”单列 / 加“菜单工具栏”）？
4. 范围：只做属性面板，还是连带把类别用到树图标 / 过滤上（见 OPT-006）？

---

### OPT-001 进展记录

**第 1 步（`d8cc69b`）：纯逻辑层，不改 UI —— 已完成**

新建 `host/QScope.Host/Services/ElementProfile.cs`（WebSmoke / HostSmoke 各自链接测试）：

- `ElementCategory` 10 类（文本 / 链接 / 图片媒体 / 按钮 / 输入表单 / 列表表格 /
  容器布局 / 窗口根 / 进度指示 / 未知），两模式共用一套词汇；
  `ElementTraits` 多标签（文本 / 字体 / 容器 / 图片 / 输入 / 值 / 顶层 / 自由几何）。
- `NodeFacts` 只取两边**已经能提供**的信号（网页标签 + `input[type]`、PyQt 的 `role`
  与能力位），不为分类去动探针——所以第 1 步零探针改动。
- `Dominant()`：网页按标签与 input type 分流（`input type=submit` → 按钮、`checkbox`
  无字体段）；PyQt 按 `role`（未收录时按类名兜底，`MyFancyButton` → 按钮）。
  混合修正：**无文字只有图片的“文本/容器”归为图片媒体**（只放 pixmap 的 QLabel）。
- `SectionsFor()`：按 traits 产出**有序段落清单**。「全部属性（高级）」永远在最后兜底，
  保证任何属性都不会因为分类而够不到；`html/body` 不给盒模型段；`<img>`/`<br>`/`checkbox`
  这类**不给文字与字体段**（旧面板会给 `<img>` 也摆上字号/字体）。
- `CategoryLabel` / `SectionLabel`：中文名，供面板标题与日志。

**第 1 步的实际效果**（已可测、但尚未接 UI）：

| 元素 | 主导类别 | 段落（顺序） |
|---|---|---|
| `<h1>` | 文本 | 标识 / 文字 / 字体与对齐 / 颜色 / 盒模型 / 说明 / 全部属性 |
| `<img>` | 图片媒体 | 标识 / 盒模型 / 说明 / 全部属性（**不再有文字与字体**） |
| `<a>` | 链接 | 标识 / 文字 / 字体与对齐 / 颜色 / 盒模型 / 说明 / 全部属性 |
| `<html>` | 窗口根 | 标识 / 说明 / 全部属性（**不再有盒模型**） |
| `QPushButton` | 按钮 | 标识 / 文字 / 字体 / 几何 / QSS / 源码定位 / 说明 / 全部属性 |
| `QLabel`（仅图片） | 图片媒体 | 标识 / 几何 / **图片与图标** / QSS / 源码定位 / 说明 / 全部属性 |
| `QMainWindow` | 窗口根 | **窗口** / 标识 / 几何 / QSS / 源码定位 / 说明 / 全部属性 |
| `QSpinBox` | 输入表单 | 标识 / 文字 / 字体 / 几何 / **状态 / 输入** / QSS / 源码定位 / 说明 / 全部属性 |

**第 2 步（`36537c1`）：接进 RenderPropsCore —— 已完成**

把第 1 步的段落清单接进两边的属性面板组装（不需要新属性、不需要新探针能力，
只补了 `<input>` 的 type 上报）：

- 新增 `WebNodeFacts` / `UiNodeFacts`（纯逻辑，两侧各自链接测试）：从真实节点取分类信号。
- **网页侧**：`<img>`/`<br>`/`<checkbox>`/`<html>` 这类**不再摆**「文本/字号/字体/字形/对齐」
  （旧面板给 `<img>` 也摆字号）；`html`/`body` 不再摆盒模型；没进清单的段落进最后的
  「全部属性（高级）」兜底段（默认折叠，`NewCollapsibleGroup`），**保证任何可写属性都还能改到**；
  「说明」组新增一行显示当前元素的类别。
- **PyQt 侧**：「文字与字体」段按段落清单决定是否出现——纯容器类控件（QWidget/QFrame 等）
  没有 `setText`，以前也会摆一个改不动的「文本」框；富文本片段段跟着文字段一起出现；
  其余分组（状态/外观/几何/容器布局/QSS/源码定位）本来就是按控件能力条件显示的，
  经核对与 traits 判断一致，本轮不动（避免无谓回归）。
- **兜底策略的取舍（重要）**：网页侧必须有「全部属性」兜底段——因为任何元素都能写任何
  样式属性，分类只是"少摆"，不能"不能改"；PyQt 侧不设兜底段——它的分段本来就由探针
  能力决定（探针会拒绝不适用于该控件的 SET），不存在藏住能改属性的情况。

**第 2 步的回归与修正（`5c131ae`）**：第 2 步首版只处理了"整组存在"的情况，`<img>` 这类
元素的字体类行根本没被添加，等于把颜色/字号/字体/对齐**彻底藏掉**——正是要避免的那种回归。
已把不变式改成"**每一行编辑器都会被加进某个分组**（正文段或兜底段）"，由构造成立；
`<html>` 的盒模型行同理进兜底段。**教训：这类"少摆但不能不能改"的承诺，实现上要让构造
保证，而不是靠逐条记得补。**

**第 3 步（`2ba1ba6`）：类别专属属性 + 属性回写链路 —— 已完成（网页侧）**

类别专属属性的关键难点：表单/链接/图片类的重要属性是 **HTML 属性**（placeholder /
alt / href / target），不是样式属性，回写必须写进标签。为此新建了属性回写链：

- 探针：节点上报白名单内属性 `at`；新增 `setattr`，**仅白名单可写**——
  `type`/`value`/`checked` 这类会改变控件语义或运行时状态的一律拒绝
  （属性必须能原样写回源码，这是属性回写的底线）。
- 控制器：按类别补编辑器（input/textarea → 占位符；img → alt；a → href/target；
  input 的 type 只读），走独立 `ApplyAttr` 通道；撤销同样支持（旧值从快照 `at` 取，
  原本没有该属性 → 撤销时移除）。
- 回写：`WebPatcher.Change.IsAttribute` 标记 + 属性/样式**分流**——属性写进标签
  （有则替换值，无则在开标签 `>` 前插入，自闭合标签插在 `/` 前），样式仍走原路径；
  同一元素上两类改动可共存（已测）。

**已知边界**：白名单只放了 placeholder/alt/href/target/title/name 六个纯字符串属性；
`value`（input 的当前值）**故意不做**——它是运行时状态而非 HTML 属性，写回只能写到
`value="…"` 属性上（影响初始值而非当前值），语义不对，需要单独设计。
PyQt 侧这一步**没做**——PyQt 的类别专属属性（pixmapPath/placeholderText/value/…）
探针早就上报且面板已在显示，只是分散在外观/状态组里，属"摆放"问题而非能力缺失，
留作后续整理。

**第 4 步（核实完成 2026-10-27）**：类别已用于树与过滤——PyQt 树有 `KindGlyph` +
`CategoryLabel` 徽标；「类别」下拉（`CmbCategory`）在**两种模式都接线**
（`_selectedCategory` → `UiTreeFilter.Apply` / `WebModeController.ApplyFilter`），
与关键字、隐藏开关叠加；判定在纯逻辑层（`UiTreeFilter` / `WebTreeFilter`），
PyQt 侧有 HostSmoke 断言，网页侧断言本轮补进 WebSmoke（含"类别 + 隐藏开关叠加"语义）。
此前标记"未做"是陈旧状态，本轮核实后修正。

---

## OPT-002 网页模式「文字对齐」编辑器

**状态：已完成（`e364a2a`）**

**动机**：`probe.js` 的 `SETTABLE` 支持 `text-align`，`WebPatcher` 对样式属性是通用合并
（不按属性列白名单），**整条链路早就通了，只差 UI 上没有这个控件**；PyQt 模式一直有
alignment 下拉，两模式不对称。

**实际做法**：`probe.js` 样式快照增加 `ta`（computed text-align 原值）→ `WebStyleInfo.TextAlign`
→ `WebTreeMerge.StyleEquals` 一并比较（否则改完不算"脏"，下拉回显停在旧值）→
`PropInput.TextAlign` 做四档 ↔ CSS 值互转与 computed 归一 → `MakeAlignCombo` 落在
「文字与颜色」组「字形」下方。四档：左 / 居中 / 右 / 两端；归一规则 `left|start→左`、
`end→右`、`justify→两端`、未知或空→左（与浏览器默认一致）。

**已知边界（未做）**：探针 `setProp` 拒绝空值，所以**无法把内联对齐"清除"回默认**——
真要清除得让探针支持"移除某条内联属性"，属于探针能力扩展，另立条目再说。
另外 `vertical-align` 未做（对齐是行内/表格场景才需要，优先级低）。

**验收（已通过）**：纯逻辑 5 项（归一 / 互转 / 越界兜底）+ 真实浏览器 3 项
（SET 生效 computed=center、可改回 left、树快照带上 `ta`），WebSmoke 106 项全过。

---

## OPT-003 单步撤销（Ctrl+Z）

**动机**：目前只有"丢弃全部改动"和源码历史回退，**没有单步撤销**。做视觉微调时
Ctrl+Z 是强需求（改错了只能手动改回去）。

**现状约束**：改动记录在 `_changes`（同元素同属性保留最新值），只保留最新态，
**没有历史栈**；网页侧改的是页面内联 style，PyQt 侧改的是运行时控件属性。

**状态：网页模式已完成（`34c22a4`）；PyQt 模式拆到 OPT-007。**

**实际做法**（选了命令栈，但"旧值"不是从编辑器传，而是从快照 + 改动记录推断）：

- 探针：节点新增 `il`（元素**自身**的内联声明表）与 `xt`（文本是否被 `MAX_TEXT` 截断）；
  新增 `unset(path, prop)` 移除内联属性，**仅对 `SETTABLE` 开放**（否则就成了"随便删页面属性"的后门）。
- `UndoPlan`（纯逻辑，链进 WebSmoke）决定一条改动怎么撤：
  会话内改过 → 还原上一条记录的值（最准）；原本内联过 → 还原内联原值；
  **原本没内联 → 移除内联**（关键：不能把继承来的值钉成内联，否则越撤越脏，
  回写还会多出一堆本来不存在的声明）；文本被截断 → 放弃该条（宁可不撤，不能丢字）。
- `WebModeController` 维护撤销栈（上限 100）：`ApplySet` 在改动**生效前**取旧值压栈；
  `UndoLastChangeAsync` 执行撤销并**同步维护 `_changes`**（还原上一条或整条删除），
  保证「保存修改」不会把撤销掉的东西又写进源码。
- 撤销栈清空时机：换工程 / 丢弃改动 / 重载页面 / **回写成功后**
  （回写后页面内联已是新基线，再撤会按旧基线还原成错的）。
- `MainWindow` 接 Ctrl+Z：焦点在属性面板输入框里时**让给 TextBox 自己的文本撤销**
  （不抢快捷键），其余情况撤销上一条页面改动。

**已知边界**：撤销不跨页面重载与回写；文本超过 80 字（`MAX_TEXT`）的那条改动不记录；
PyQt 模式未做（见 OPT-007）。

**验收（已通过）**：纯逻辑 7 项（三种分流 + 截断保护 + 优先用上一条记录）；
真实浏览器 3 项（内联声明上报、`unset` 移除内联后回到样式表值、`unset` 守卫），
WebSmoke 116 项全过。

---

## OPT-004 字体选择框宽度策略

**动机**：当前是 `MinWidth=120 / MaxWidth=260 + 左对齐 + Height=22`，在 `Width=Auto`
下**宽度会随文字内容在 120–260 之间变化**：长字体名放得下，但打字时框宽会轻微抖动，
且与颜色框（固定 90）、数值框（固定宽度）风格不一致。

**两个选项**

- A. 固定宽度（如 200）：观感稳定、与其它行对齐一致。
- B. 保持自适应：更接近 PS 的"框随内容"手感，但会抖动。

**待定**：需要你实际看一眼两种效果再定（这是纯观感取舍，代码量都很小）。

---

## OPT-005 探针残留进程清理

**状态：已完成（`3ff491f`）**

**动机**：`KillExisting` 在实测中匹配不到残留的探针进程，可能出现"上一次的探针没退干净
→ 本次注入到旧进程 / 两个探针抢同一个 stdin-stdout 协议"。

**根因（读代码 + 实测确认）**：旧实现只用一条外部查询过滤，且判定是
`CommandLine.Contains('<工程路径>')` —— **区分大小写**。Windows 路径大小写不敏感，
而工程记录里的路径大小写未必与启动时一致，于是永远匹配不上；另外目标进程若以更高
权限运行，读不到它的命令行（返回空），同样漏判；入口以相对路径启动时命令行里
根本没有工程路径。

**实际做法**（主路径精确 + 兜底宽松，两个极端都不走）：

- **主：记录 PID + 启动时刻**。`Start` 成功后把 `LaunchedPid` / `LaunchedStartTime`
  写进工程记录（`ProjectRecord.LastProbePid/LastProbeStart`）；下次启动先
  `KillRecorded`。复核必须**同时**满足"进程名仍像 python"和"启动时刻一致（容差 2 秒）"，
  任一不符即视为 PID 被系统复用 → **绝不结束**（宁可留残留也不误杀陌生人）。
  正常停止时清空记录，不留可能被复用的旧 PID。
- **兜底：命令行匹配**，但判定挪到 C#（`ProbeCleanup.CommandLineMatches`，可测、无
  shell 转义坑）：**不区分大小写**；要求"含入口名"且"工程路径**或**解释器路径至少
  命中一个"——只有入口名、两个路径都不沾的一律不动（避免误杀别人的 python）。
  枚举改为一次 CIM 查询取回所有 python* 的 PID+命令行；输出显式按 UTF-8 读
  （命令行可能含中文路径）；结束用 `Kill(entireProcessTree: true)`。

**已知边界**：命令行兜底仍是启发式——若某个无关进程的命令行恰好同时含该工程的
路径与入口名（例如在 IDE 里以调试方式跑同一个工程），仍会被结束；这是"记录丢失时的
尽力而为"，主路径（PID）不受影响。沙箱内 CIM 看不到自己启动的进程，故兜底路径只能
用一次性脚本验证管道（已验证：查询/解析/匹配/小写路径命中均正确）。

**验收（已通过）**：HostSmoke 新增 14 项——命令行匹配 6 项、PID 复核 6 项，
以及**真进程**验证 2 项（错配启动时刻不误杀 / 按记录真正清掉）；HostSmoke PASS。

**顺带产出**：新增被测夹具工程 `tests/fixtures/pyqt_demo`（零外部依赖的 PyQt6 小工程，
覆盖文本/富文本/按钮/勾选/数值/下拉/列表/表格/树/分隔条/图标图片），让 HostSmoke 与
`acceptance_pyqt_project.py` 在任何机器上都能直接跑；`start.bat smoke` 不带参数时默认用它。

---

## OPT-006 类别用于树图标与过滤

**状态：已完成（`abfbef3`）；PyQt 侧类别过滤留作剩余项**

**动机**：DOM / 控件树现在只有文本标签。有了 OPT-001 的类别后，可以在树节点上显示
类别图标/徽标，并支持"只看图片""只看文本"这类类别过滤——长页面里找元素会快很多。

**依赖**：必须先有 OPT-001 的特征层（否则要重复维护分类）。

**方案要点**：树模板加一个小的类别色点/字形；搜索框旁加类别下拉（多选）。
过滤复用现有 `WebTreeFilter` / `ApplyFilter` 的 `UIVisible` 机制。

**实际做法**

- **徽标（两模式都有）**：`WebNode.CategoryLabel` 与 `UiNode.CategoryLabel` 都是
  **现算、不落快照**（`ElementProfile.CategoryLabel(Dominant(...Facts.Of(node)))`），
  改分类规则时树上的徽标与属性面板的段落自动同步，不会出现"树上是新类别、过滤还是老规则"。
  样式：`FontSize=10` + `TextDimBrush`，紧跟标题、在状态字形之前（两个树模板各一处）。
- **类别过滤（仅网页）**：`WebTreeFilter.Apply` 增加 `category` 参数，命中与否按
  `ElementProfile.Dominant` 现算；界面是搜索框左侧的 `CmbCategory` 下拉
  （`CategoryFilter_Changed` → `ApplyCurrentFilter`），空选项表示不过滤。
- **断言**：`WebSmoke/Program.cs` 新增类别徽标与过滤相关断言（+41 行）。

**后续（2026-10-20 补齐）**

- **两侧断言已补齐**：WebSmoke 5 条（含"祖先自动展开"、"changed 只报变化"），
  HostSmoke 新增 11 条（关键字 / 隐藏 / 内部窗口 / 类别 四条件叠加 + 清空恢复）。
- **PyQt 过滤抽成纯逻辑**：`host/QScope.Host/Services/UiTreeFilter.cs`。原先这段判定是
  `MainWindow.ApplyFilter()` 里的局部函数，与 3774 行的主窗口绑死，HostSmoke 调不到，
  四个条件叠加的行为**一条回归都没有**；现在主窗口只传条件，判定全在纯逻辑层，与
  `WebTreeFilter` 对称。
- **修掉一个真实可用性缺陷**：类别过滤原先只把祖先"设为可见"、**没有展开**，
  于是选了「图片媒体」看到的是一个折叠的根，看起来像"全被筛没了"。两侧统一改成
  "命中项所在路径自动展开"（`kidVisible && (kw.Length > 0 || category != null)`）。
- **纠一处误判**：过滤本身 PyQt 侧早就实现了（`ApplyFilter()` 直接读 `_selectedCategory`），
  2026-10-20 体检时按调用签名推断成"没接"是错的 —— 判功能有没有接，要看实现体，不看签名。

**事故记录（重要）**：`abfbef3` 新加的 3 条类别过滤断言**从提交起就是红的**——
夹具没给 `Visible = true`，而 `WebNode.Visible` 是 `bool` 默认 `false`，
`showHidden=false` 会把它们全掐掉；第 2 条断言还把"无命中旁支该收起"写成了"该可见"。
清单和提交信息都没提，直到 2026-10-20 体检真跑才暴露（`WEB_SMOKE FAIL（3 项失败）`）。
教训：**断言写进代码 ≠ 行为被守住，必须真跑一遍**；而"跑测试"这件事本身也得有人验证。

**待做**

- 树节点上的"类别图标"：目前是文字徽标，不是图标（`ElementProfile` 已能给出类别，
  配图标只需一张映射表 + 字形/几何资源）。

**已知边界**：类别不落快照，每次渲染现算——节点多时有 CPU 成本，
但换来"改规则不改数据"的一致性，且 `ElementProfile` 全是纯函数、无 IO。

---

## OPT-007 PyQt 模式单步撤销

**状态：已完成（`079fa21`）**

**动机**：OPT-003 只做了网页模式。PyQt 模式同样是"改错了只能手动改回去"，
且改动方式不同（直接改运行时控件属性 + 注入 QSS 覆盖），不能照搬网页实现。

**为什么不能照搬**：网页侧撤销的基石是"能移除内联属性"（`unset`），而 PyQt 探针的
`apply_set` 是往控件上写值、QSS 覆盖记在 `_style_overrides` 里，**没有"移除属性"的对应操作**。

**实际做法**：**由探针拥有撤销**——它本来就记着"改了什么"（`_user_changes` 供 PATCH 回写），
也就该由它记"怎么改回去"；宿主只记改动顺序。

- 探针新增 `UNSET:<hexid>:<prop>`：每次 `SET` 前用 `_read_prop` 记下"这一步要还原成什么"
  （同属性多次改 = 多步可退，单属性上限 50 步）。旧值带类型：
  - `None`：原本没有我们的覆盖 → 撤销 = **移除覆盖**（QSS 从 `_orig_stylesheet` 重建，零残留）；
  - `("css", 键, 旧声明值)`：把覆盖写回旧值；
  - `("font", 字体属性值, 键, 旧声明值)`：字体类属性，**QFont 属性与 QSS 声明都要还原**
    （只还原一半会出现"看着变了但面板值不对"）；
  - 字符串：直接用 `SET` 写回去（文本 / 几何 / 提示等直接属性）；
  - 读不到可靠原值的属性（如 `pixmapPath`）**不进历史**，`UNSET` 时如实回报。
- `_style_override` 拆出 `_apply_overrides`（移除覆盖后必须重建样式表，否则"撤了没反应"）；
  `_set_font` 由 `@staticmethod` 改为实例方法（要记 `_orig_font`）。
- 下划线/删除线共用 `text-decoration`：撤销时按当前字体状态重算，避免两个开关互相踩。
- 撤销**同步 `_user_changes`**：没有上一步就整条移除 → PATCH 回写与"未回写控件数"自动回退；
  `_clear_committed_changes` 同时清撤销历史（已写进源码的属性再撤销会与源码不一致）。
- 宿主：`ProbeSession` 增加 `CommandSent` 事件（会话层是命令唯一出口，各编辑器不必逐个改造）；
  `MainWindow` 记 `(控件, 属性)` 顺序栈，Ctrl+Z 发 `UNSET`；换工程 / 源码回写成功后清栈。

**已知边界**：富文本片段（`SETSEG`）不进撤销栈；布局类属性（margin/spacing/stretch）与
pixmap/icon/svg 属性暂不支持撤销（读不到可靠原值，会如实回报"没有可撤销的改动"）；
撤销不跨源码回写（回写后历史作废）。

**验收（已通过）**：新增 `tests/test_undo.py` 17 项——无残留还原、多步回退、
字体与 QSS 双还原、改动记录同步、回写后历史作废、不支持属性不进历史；
`run_all` 21/21；WebSmoke 116 项全过。

---

## OPT-008 构建闸门：解决方案级编译纳入提交前检查

**状态：已完成（2026-10-20 体检修复）**

**动机（真实事故，不是假设）**：`abfbef3` 给 `WebNode.cs` 加了 `CategoryLabel`，
它依赖 `ElementProfile` 与 `WebNodeFacts`。测试工程是**链接主壳真实源码**编译的，
链接清单没跟着加文件 —— 于是 `HostSmoke` / `WebAcceptance` 直接 CS0103 / CS0234，
`start.bat smoke` 与 `start.bat accept-web` 两条验收入口失效。而 `WebSmoke` 两个文件都链了，
它的 100+ 项断言一直是绿的，**把问题盖住了**。提交前只编了主壳（`QScope.Host.csproj`），
没编整个解决方案，所以没发现。

**方案**：把"解决方案级编译"变成一个一键命令，并写进提交前清单。

- `start.bat build-all`：`dotnet build QScope.sln -c Debug`，任一项失败即非零退出。
  与 `start.bat` 的其它子命令一致（纯 ASCII、错误给人话）。
- 提交前清单（`docs/dev-workflow.md` 的同类要求延伸到本项目）：
  **改了 `host/` 下任何被测试工程链接的源码 → 必须跑 `build-all`**，因为
  "链同一份源码"意味着主壳能编 ≠ 测试工程能编。

**本次同时修掉的**：`HostSmoke` / `WebAcceptance` 补齐三个 `Compile Include`
（`Services\ElementProfile.cs`、`Web\WebNodeFacts.cs`）；`HostSmoke` 入参支持相对路径
（此前 `root` 相对时会被 ProbeSession 拼两次，报 `root\root\main.py` 不存在）。

**验收（已通过）**：`dotnet build QScope.sln` **0 警告 0 错误**（5 个项目全出 dll）；
`HostSmoke tests\fixtures\pyqt_demo`（相对路径）**PASS**（树 7 次 / history / css / cleanup / profile 全 ok）。

**教训**：链接式测试工程没有"自动包含新文件"这回事。给共享源码加依赖时，
必须同时问一句"还有谁链了这份源码"。

---

## OPT-009 菜单项（QAction）枚举

**状态：已完成（2026-10-20）**

**动机（先做了实测，不是猜）**：写了个临时演示程序（主窗口 + `menu.popup()` + 子菜单），
注入探针后分别在「菜单打开中 / 关闭后」抓树，结果：

```
[菜单打开中] windows=3   main:vis / menu:vis / menu:hid
     -> menu children: []        ← 空壳
[菜单关闭后] windows=3   main:vis / menu:hid / menu:hid
     -> menu children: []
```

也就是说：**菜单能进树、能正确标 visible/hidden，但里面一个项都没有**。
根因很直接：`QAction` 不是 `QWidget`，`child_widgets()` 只认 QWidget，
所以菜单节点永远是 0 个子节点——用户看不到「这一项文案对不对 / 是不是被禁用了 /
有没有快捷键」，而这正是查菜单类问题的第一手信息。

**实际做法**

- 探针 `serializer.menu_actions()`：只对 `QMenu` / `QMenuBar` 枚举 `actions()`，
  每项上报 `text / shortcut / enabled / checkable+checked / separator / hasSubmenu`，
  节点带 `isAction=True`、`id` 用 `a<hex>` 前缀（与控件的 `q<hex>` 区分）。
  **只对菜单类枚举**是刻意的：任意 QWidget 都可能有 actions()（右键菜单用），
  全摊出来会让树凭空多出大量噪音。
- 宿主 `UiNode` 增加对应字段；`DisplayTitle` 对菜单项特判（分隔线显示为横线、
  有快捷键就并排显示），`KindGlyph` 用 `▸`，勾选项在状态位显示 `✓`。
- 属性面板：`RenderPropsCore` 开头分流到 `RenderActionProps()` **只读**面板。
  为什么不做编辑：QAction 改的是运行时状态，源码里那行是 `menu.addAction("…")`，
  现有回写链路（AST 定位控件创建语句）对不上，硬做就是"看着能改、保存不了"的假入口。
- 选中菜单项不再发 `SELECT:`（探针里没有这个 id，只会产生噪音）。

**验收（已通过）**

- `tests/smoke_windows.py` 新增一组断言：`New` 入树、`Locked` 上报 `enabled=false`、
  分隔线 `separator=true`、`More` 上报 `hasSubmenu=true` 且子菜单里 `Deep Item` 也在、
  菜单项一律不带 `srcPath`（否则面板会显示假行号）、不被当成窗口。
  演示程序相应扩成 菜单栏 + 菜单 + 分隔线 + 禁用项 + 子菜单，实测 **6 个动作**全部入树。
- 全量：Python 回归 21/21、`e2e_injection` PASS、`HostSmoke` PASS、`WebSmoke` PASS、
  `dotnet build QScope.sln` 0 警告 0 错误。

**已知边界 / 后续**

- 菜单项只读，不支持改文案/启用状态（要支持得先做 `addAction(...)` 的 AST 回写，另立条目）。
- 普通控件上用 `addAction()` 挂的右键菜单动作**没枚举**（同上：噪音与收益权衡）。
- 「弹一下就关」的浮层（Tooltip、右键菜单）关闭后不保留快照 —— 见 README §七 待办。

---

## OPT-010 浮层快照（菜单 / 提示关闭后仍可查）

**状态：已完成（2026-10-20）**

**动机**：工具提示和右键菜单往往**弹一下就关**。关闭之后有两种消失方式：

1. 对象还在、只是隐藏 —— 树里仍在，但 `visible=False`，被宿主默认的
   「不显示隐藏元素」整片过滤掉，等于看不见；
2. 对象被销毁（局部 QMenu、`exec()` 返回后失引用）—— 直接从 `topLevelWidgets()`
   消失，树里连节点都没了，用户想回头核对「刚才那一项叫什么」完全无从下手。

**实际做法（两层，缺一层都不完整）**

- **探针 serializer**：`windowKind` 为 `menu` / `tooltip` 的窗口恒报
  `visible=True` + `transient=True`。理由：菜单 99% 时间是收起的，
  `QAction.isVisible()` 也跟着变 False，照实上报就永远被过滤掉。
  这与 OPT-009 里"菜单项恒报可见"是同一条口径。
- **探针 runtime**：`_merge_snapshots()` 在每次 dump 时缓存浮层类窗口的最后一份快照；
  某个 id 从实时列表消失后（被销毁），把快照补回窗口列表，节点带
  `snapshot=True` / `snapshotNote`，`visible` 强制为 True。
  - 只缓存 `menu` / `tooltip`：对话框关掉就消失是预期行为（能重新打开），
    缓存它只会在树里堆历史窗口。
  - 最多 3 份，新的挤最旧的；同一 id 还活着始终用实时节点；深拷贝后再标记，
    绝不把 `snapshot` 写进缓存本体（否则下一轮会"快照套快照"）。
- **宿主**：`UiNode` 增 `Snapshot / SnapshotNote / Transient`；标题加「（快照）」、
  状态位显示「快照」、窗口组加备注；**快照节点不发 SELECT**（id 已失效）、
  **不显示预览图**（控件没了，留着上一张图会误导）。

**验收（已通过）**

- `tests/smoke_windows.py`：演示程序在 1200ms 弹一个含 `Ephemeral Item` 的菜单，
  3000ms `close()` + `deleteLater()`；测试轮询发 TREE 直到快照出现，断言
  快照存在、`windowKind=menu`、`visible=True`、`snapshotNote` 非空、
  子项里仍有 `Ephemeral Item`。实测通过。
- 全量：Python 回归 21/21、`e2e_injection` PASS、`HostSmoke` PASS、`WebSmoke` PASS、
  `smoke_windows` PASS、`dotnet build QScope.sln` 0 警告 0 错误。

**已知边界**

- 快照只是"最后一次看到的样子"，不会跟着再更新；同一时间最多 3 份。
- QToolTip 的上报依赖它作为窗口出现在 `topLevelWidgets()`；某些平台/样式下
  tooltip 由平台直接绘制、没有 QWidget，这种情况抓不到（运行时探测的固有边界）。
- 快照节点不可改、不可截，只用于核对内容。

---

## OPT-011 自绘弹窗替换系统 MessageBox（含崩溃限流）

**状态：已完成（2026-10-20）**

**动机（体检结论，非推测）**：全项目 22 处系统 `MessageBox.Show`，分布 5 个文件。
dudu-craft 硬规则明确「**禁止系统报错弹窗**：所有提示/确认/错误用自绘弹窗」。
更实际的问题是**崩溃兜底那一处**：`App.OnUnhandled` 直接把
`e.Exception.ToString()`（一整屏 C# 堆栈）弹给"不懂代码的小白"用户，
而且没有任何限流——异常发生在渲染/定时器回调里时，弹窗本身又触发一次渲染，
于是同一异常反复抛出、对话框一屏接一屏，用户连复制日志路径都做不到。

**实际做法**

- 新增 `Views/ThemedDialog.cs`：代码构建的深色弹窗（**不新增 XAML 文件**），
  四种语义 `Info / Warn / Error / Question`（色点区分）+ `Confirm()` + 三态
  `Ask()`（网页刷新那种「保留 / 丢弃 / 取消」）。样式取 App.xaml 现有令牌
  （BgBrush / Panel2Brush / AccentBtn …），取不到时用同值兜底，设计器里也能显示。
  - 细节：无边框圆角、可拖动、Esc=取消、回车=主按钮、详情默认折叠（可选中复制）、
    自适应内容宽度、长文本换行。
  - **绝不回退到 MessageBox**：构造/显示失败只写日志并静默放弃（规则不许系统框）。
- 新增 `Services/AppLog.cs`：把原先写在 App 里的落盘日志抽出来（崩溃日志
  `%APPDATA%\QScope\crash.log`，1MB 轮转），保证"用户看不到弹窗时还能把日志发过来"。
- 新增 `Services/CrashPopupThrottle.cs`：纯时间逻辑的限流器，**30 秒内最多弹一次**，
  被压掉的次数累计并在下次弹窗正文里合并说明（"另有 N 次同类错误"）。
- `App.OnUnhandled` 改成：写日志 → 限流 → 人话弹窗（发生什么 + 日志路径），
  堆栈收进「显示详情」。
- 22 处调用点逐个替换，语义不变（OKCancel → `Confirm`；YesNoCancel → `Ask`；
  Warning/Error/Information → `Warn`/`Error`/`Info`）。

**验收（已通过）**

- `HostSmoke` 新增 9 项：限流 6 项（首次弹、30 秒内不弹、累计计数、超时后重弹并带回
  合并数、重弹后清零）+ **自绘弹窗在 STA 线程真实构造**（这条很关键：ThemedDialog
  失败是静默的，不测就等于"坏了没人知道"）+ 崩溃日志可写。
- 全量：`dotnet build QScope.sln` 0 警告 0 错误、Python 回归 21/21、`e2e` PASS、
  `HostSmoke` PASS（dialog ok）、`WebSmoke` PASS、`smoke_windows` PASS。
- `grep MessageBox` 在 `host/` 下只剩注释里的说明，**零调用**。

**未验证 / 已知边界**

- 弹窗的**视觉**没用眼睛看过（HostSmoke 只验构造成功与结构，不验像素）：
  圆角、间距、按钮配色需要真机点一次确认。
- 限流只针对崩溃弹窗；业务确认框（保存/回退/移除）不受限流影响。

**顺带修掉**：`start.bat` 构建失败提示里的 "Send the errors above to Doubao."
改为面向用户的说明（产品文案里出现某个助理名不合适）。

---

## OPT-012 数据项枚举（列表行 / 表格单元格 / 下拉选项 / 页签 / 表头段）

**状态：已完成（2026-10-26）**

**动机（先实测，不是猜）**：构造一个带 `QListWidget` / `QTableWidget` / `QTreeWidget` /
`QComboBox` / `QTabWidget` 的窗口，注入后抓树，结果是：

```
QListWidget   name=''  children=2   → 只有 qt_scrollarea_hcontainer / vcontainer
QTableWidget  name=''  children=5   → 两个无文本 QHeaderView + 3 个内部容器
QComboBox     name=''  children=0   → 三个选项、当前选中值全丢
QTabWidget    name=''  children=0   → "设置"/"关于"两个页签全丢
QHeaderView   role=Unknown           → 表头文字（列A/列B）看不到
```

与 OPT-009 完全是同一个病：**这些对象都不是 QWidget**，`child_widgets()` 只认 QWidget。
菜单那一层补了 `menu_actions()`，model/view 与页签这层从来没补。后果很具体——
"第三行那格数据对不对""这个下拉选中的是哪一项""这个页签叫什么"，工具全都答不上来，
而 README 却写着"启动即抓全部控件层级"。

**实际做法**

- `serializer.data_items()`：按控件类型分流枚举，节点带 `isItem=True`；
  另给 `QTableWidget` 上报 `rowCount/columnCount`、`QTabWidget/QComboBox` 上报
  `currentIndex`、各类上报 `itemCount`。
- **表格按"行"组织**：每行一个节点，标题就是该行的内容（`第 1 行：A1 | B1`）——
  一眼能扫"哪一行的数据不对"；列数 ≤ 8 时再把单元格展开成子节点。
- **限量**：表格前 20 行 × 12 列、列表/树/下拉前 50 条、树深度 3 层；
  被截断时附一条 `itemNote=truncated` 节点写明"共 N 项，仅显示前 M 项"。
  不限量的话，后台那种几千行表格会把树和 JSON 一起撑爆。
- **`QTabWidget` 内部的 `QTabBar` 不重复枚举**（页签由 `QTabWidget` 统一报），
  否则同一组页签在树上出现两遍。
- 宿主：`UiNode.IsItem` → 走 `RenderItemProps()` 只读面板（与菜单项同一形状），
  选中不发 `SELECT`（id 是"控件 id + 位置"拼的，探针里查不到）。
- `ElementProfile` 新增 `ElementCategory.Item`：不单独给类别的话，`QTableRow` 会被
  类名兜底猜成"列表表格"、`QComboBoxItem` 猜成"输入表单"，徽标与类别筛选都指错。
  顺带修掉一个旧误判：`QAction`（菜单项）的 role 是 `Action`，此前没进类别表，
  被类名兜底猜成「容器布局」——现在映射到「按钮」（命令语义）。

**验收（已通过）**：`tests/test_serializer_coverage.py` 覆盖列表/树/表格/下拉/页签/表头
的枚举、当前项标记、行标题拼接、20 行与宽表限量；`HostSmoke` +5 项（数据项类别、
不给文字特征、内部子控件过滤）。实测树输出里行/单元格/页签/表头文字全部可见。

**已知边界**

- 只读：数据项的写入在业务代码里（`addItem`/`setItem`/`setTabText`），
  没有可安全定位的源码行，硬做就是"看着能改、保存不了"的假入口。
- 单元格合并、排序后的显示顺序、`QTableWidget` 的自定义 delegate 渲染内容都不体现。
- `QListView`/`QTableView` + 自定义 model（非 Widget 版）**没有枚举**——取数据要走
  `model.index()`，与 `Q*WidgetItem` 是两套 API，需要单独一条（暂未做）。

---

## OPT-013 控件文本取值与角色覆盖

**状态：已完成（2026-10-26）**

**动机（实测 57 个控件实例）**

1. `widget_text()` 只认 `text()`，于是 **16 个常见控件在树上没有名字**：
   QTextEdit / QPlainTextEdit / QComboBox / QLCDNumber / QListWidget / QTreeWidget /
   QTableWidget / QTabWidget / QTabBar / QGroupBox / QToolBox / QProgressDialog /
   QWizardPage / QMenu / QMenuBar / QStatusBar。用户没法区分"哪个是哪个"。
2. `role_of()` 只按**精确类名**查表，实测 **17 个常见控件是 `Unknown`**：
   QDateTimeEdit 族、QCalendarWidget、QKeySequenceEdit、QToolBox、QDialogButtonBox、
   QHeaderView、QGraphicsView、QMdiArea、QColorDialog、QFontDialog、QProgressDialog、
   QWizardPage、QSplashScreen、QSizeGrip、QRubberBand。**自定义子类也一律 Unknown**
   （`class MyButton(QPushButton)`），全靠 `ElementProfile` 按类名字符串猜，
   `QToolBox` 被猜成"输入表单"、`QCalendarWidget` 猜成"容器布局"。

**实际做法**

- `control_text()`：按控件类型取"能代表它"的那段文字（currentText / toPlainText /
  title / tabText / itemText / currentMessage / labelText / 菜单栏 action 拼接 /
  数值 / 条数摘要），并截断到 200 字（文本域可能有几十万字，全塞进 JSON 会让
  每 1~2 秒一次的 dump 变慢）。
- `role_of()` 支持**实例入参并沿 MRO 往上找**：自定义子类与未收录派生类都能落到已有角色；
  字符串入参保持旧行为（日志与测试在用）。映射表补了日期时间族、日历、折叠面板、
  表头、图形视图、MDI、对话框族，以及抽象基类（`QAbstractButton`/`QAbstractItemView` 等，
  给 MRO 兜底用）。实测 `Unknown` 从 17 个降到 **0**。
- **可写性标记**（关键，避免"看着能改、改了就报错"）：探针上报 `textEditable` /
  `valueEditable`。下拉框的值是 `currentText`、分组框走 `setTitle`、页签走
  `setTabText(i)`、状态栏是 `showMessage` —— 它们**有文字但没有 setText**，
  面板据此给只读行而不是编辑器（`QLCDNumber` 有 `value()` 却没有 `setValue`，同理）。

**验收（已通过）**：`test_serializer_coverage.py` 41 项（文本取值 8 项、截断、密码框
不回明文、MRO 与字符串入参 6 项、可写性 5 项、条数/当前页 3 项）。`HostSmoke` 108 项 PASS。

**已知边界**：`QMenuBar` 的标题是"菜单栏：编辑 / 视图"这种拼接（它自己没有文字）；
表头段标题取 `headerData`，自定义 delegate 画的表头取不到。

---

## OPT-014 网页表单/媒体状态位

**状态：已完成（2026-10-26）**

**动机**：网页侧元素枚举本身是完整的（SVG 折叠、节点上限、truncated 提示都有），
但**状态位一条都不报**。于是"按钮为什么点不动""这张图是不是破的""输入框里现在填的什么"
在网页模式里根本查不出来 —— 而 PyQt 侧一直有 `enabled` / `value` / `checked`，
同一个问题在两种工程上能查到的信息完全不同。

**实际做法**

- `probe.js` 新增 `stateOf()`：`disabled`（含 `aria-disabled`）、`readonly`、
  `checkbox/radio` 的 `checked`、输入框当前值（**密码框只给掩码**，与 PyQt 探针同一口径：
  树界面与 `%TEMP%` JSON 都可能被旁观）、`select` 当前选中项、`img/video/audio` 的 `src`、
  **破图判定**（有 src、已加载完、`naturalWidth === 0`）、`details.open`。
- `ownText()` 只取第一个直接文本节点，于是 `<button><span>保存</span></button>`
  （图标+文字按钮的标准写法）在树上是个没名字的 BUTTON。新增 `tx`：直接文本为空时才取
  子元素文字，**只用于树标题与只读提示** —— setText 改的是直接文本节点，这段改不了，
  面板必须标明"来自子元素，只读"。
- `WebNode` 增 `State`(WebStateInfo) / `DescendantText`；树上 `StatusGlyph` 显示「禁用」「破图」；
  面板在「元素」组补只读状态行；`WebTreeFilter` 的关键字命中加上 `DescendantText`
  （否则"树上有字却搜不到"比不显示更让人困惑）。
- `WebTreeMerge.NodeChanged` 必须比较新字段：漏了的话用户点了复选框、禁用了按钮，
  重抓时节点不刷新，树上的「选中/禁用/破图」标记会僵在旧值上。
- `demo-web/index.html` 新增「表单与嵌套文字」区块（禁用按钮、只读框、勾选、密码框、
  select、故意缺失的图片、span 文字按钮、details），让这条链路有真实场景可测。

**验收（已通过）**：`WebSmoke` +10 项（勾选 / 当前值 / 密码掩码 / 只读 / 选中项 /
禁用 / 资源地址 / 破图 / 嵌套文字回退），160 项全过。

**已知边界**：伪元素（`::before/::after`）内容不报；`contenteditable` 的当前内容不报；
`<canvas>` 无内容可报。

---

## OPT-015 回归可靠性：脚本退出码 + 孤儿回归入口

**状态：已完成（2026-10-26）**

**动机（两条都属于"绿着但其实没守住"）**

1. `run_all.py` 只看子进程 `returncode`，而 **4 个脚本只 `print("... FAIL")`、
   从不 `raise SystemExit`**（`test_set` / `test_undo` / `test_richtext` /
   `test_custom_text`）。它们断言红了退出码仍是 0 —— 汇总照样报"21/21 全过"。
   这和 OPT-006 记下的事故同源：**断言写进代码 ≠ 行为被守住**。
2. `tests/ViewportSmoke/`（340 行，真实 WebView2 + CDP 量几何）在解决方案里、
   实测 PASS，但 `start.bat` 与 README **完全没有入口与记载** —— 写了却没人跑，
   改视口逻辑时它拦不住任何东西（OPT-008 的教训）。

**实际做法**

- 4 个脚本补 `raise SystemExit(0 if ok else 1)`；`run_all.py` 再加一道兜底：
  **退出码非零 或 输出里出现 `\bFAIL\b`** 都判失败，并对"打了 FAIL 但退出码是 0"
  的脚本单独提示（新脚本忘了写退出码也拦得住）。父子两端统一 `PYTHONIOENCODING=utf-8`，
  否则中文断言名在管道里按 cp936 解、乱码后连 FAIL 都认不出。
- `start.bat vp-smoke`：编译并跑 `ViewportSmoke`，与其他子命令同一形状（纯 ASCII、CRLF）。
- README：文件表补 `ViewportSmoke` 与 `test_serializer_coverage`；§五 能力边界补
  数据项、控件文本、内部件三行；§六 基线更新为 2026-10-26 的实测数字并保留旧基线对照。

**验收（已通过）**：`start.bat vp-smoke` → `VIEWPORT_SMOKE PASS`；
`run_all` 22/22；`HostSmoke` 108 / `WebSmoke` 160 / `WebAcceptance` PASS（节点 46、
源码可定位 46、3 处改动 / 1 文件、CSS 分流 style.css）/ `smoke_windows` PASS。

**已知边界**：`\bFAIL\b` 是启发式——脚本若把 FAIL 当普通文案打印会被误判为失败
（当前没有任何脚本这么做）。真正的根治是每个脚本都写退出码，兜底只是防漏。

---

## OPT-016 网页 Shadow DOM / iframe 内容枚举

**状态：待定**

**动机**：`probe.js` 只走 `el.children`（light DOM），于是**整片内容抓不到**：
Web Components 的 shadow root 内部、同源 iframe 的子文档。现代组件库（以及任何用
`<iframe>` 嵌报表/播放器的页面）在树里只剩一个空壳宿主元素，且**没有任何提示**
说明"这里面还有内容，只是没枚举"——这比看不到更糟，用户会以为页面就这么点东西。

**方案要点（未想清楚的部分已标注）**

- shadow root：`el.shadowRoot`（open 才有；closed 拿不到，这是浏览器边界）。
  枚举时把 shadow 子节点并进同一棵树，节点需带 `shadow=true` 标记，CSS 路径要区分
  （`host >>> .inner` 之类），否则**回写定位会错**——`HtmlLocator` 与 `CssPatcher`
  都按 CSS 路径找元素。
- iframe：同源可 `contentDocument`，需要拼接 iframe 内的路径；跨域拿不到（明确提示）。
- 风险：路径语法的改动会牵动回写链路（`WebPatcher`/`HtmlLocator`/`CssPatcher` 三处
  必须同时改，否则"看得见改不了"）。可能更划算的做法是**先只做"可见"**：
  枚举 shadow/iframe 内容并标记为只读，不参与回写。
- 待定问题：① 只读展示够不够用？② 路径语法用 `>>>` 还是"分段 + 段内路径"结构？
  ③ 节点上限怎么算（`MAX_NODES` 要不要按 shadow 子树单独计）？

**验收方式（想清楚后再写）**：demo-web 加一个 open shadow root + 同源 iframe 的用例，
断言内容进树、标记正确、跨域 iframe 给出明确提示、现有 160 项 WebSmoke 不回归。

---

## OPT-017 全功能离屏检查（57 项断言 + 35 张逐界面截图）

**状态：已完成（2026-10-26）；附带 5 条待优化项，见文末**

**动机**：这个项目一直有个没解决的问题——**界面效果只能靠人眼看**。单元测试和冒烟能证明
"数据对"，但证明不了"面板真的长这样"：某一组是不是没摆出来、只读行有没有变成输入框、
兜底段跑到最上面、弹窗按钮被裁掉，这些只有渲染一次才知道。而靠人眼看又意味着每次改动都要
人工过一遍，且容易漏。

**做法（不显示窗口的离屏渲染，不干扰用户桌面）**

建一个临时 harness（`ProjectReference` 指向主壳）：

1. `new App(); app.InitializeComponent();` 只加载 `App.xaml` 的深色样式资源，**不 Run**，
   因此不会去抢单实例锁，也不会弹主窗口；
2. `new MainWindow()` 只构造不 Show；
3. 反射拿私有的 `RenderPropsCore` / `RenderTree` / `PropsPanel` / `_web`，
   塞进构造好的 `UiNode` / `WebNode` / `TreeSnapshot`；
4. `Measure → Arrange → UpdateLayout → RenderTargetBitmap.Render(元素)` 存 PNG。

**关键坑（值得记住）**

- 必须**直接 `Render(元素)`**，不要先画到 `DrawingVisual` + `VisualBrush`：后者会把
  CheckBox 的勾、ComboBox 的选中值这类"视觉状态"丢掉，很容易把渲染假象误判成功能缺陷。
- 离屏仍然画不出的只有 `CheckBox` 的勾（视觉状态依赖 Loaded），这种要用**读值**核对，
  不能看像素：`CheckBox 启用 IsChecked=True` 才是可信结论。
- 分组标题是 `GroupBox.Header`（可能是字符串、TextBlock，或可折叠段的 ToggleButton），
  只查 `TextBlock` 会漏。
- `Tree` 的 `Height` 是 NaN（由父容器给），不能走"按内容高度"那条路。

**覆盖范围（57 项断言 / 35 张图，全部通过）**

| 范围 | 场景 |
|---|---|
| PyQt 属性面板 | 按钮（可改文本/QSS/源码定位）、窗口根、表格（只读文本+数据组）、下拉框（只读+当前项）、数据项三类（表格行/下拉项/表头段）、菜单项、富文本+片段、密码框、图片、布局内控件、进度条、纯容器、SVG |
| 网页属性面板 | h1、img（alt+破图）、input（占位符+当前值）、a（href/target）、html（无盒模型）、嵌套文字按钮、div 容器、checkbox |
| 树与过滤 | 树的字形/徽标/状态字/菜单项/内部件/数据行；关键字·隐藏·内部件·类别四条件叠加 |
| 弹窗 | 信息 / 警告 / 错误 / 确认 / 三态 / 错误详情展开；取色器；改动历史；回写预览 |
| 主界面 | 工程库首页、工作区空态（工具栏、两栏、状态栏） |

**顺带修掉（实现与设计不符）**：网页属性面板的「全部属性（高级）」兜底段原本在
`RenderPropsCore` 开头就 `_propsPanel.Children.Add`，于是**排在整个面板最上面**——
与设计说明（"兜底段永远在最后"）和「说明」组里那句"在下方「全部属性」里仍可修改"
直接矛盾。改成 `append:false` 创建、方法末尾再挂到末尾，并补一条断言钉住位置。

**待优化（本轮只记录，未改）**

1. 取色器内容左边距为 0：「预设色板」「R/G/B」标签贴着窗口左边缘（`ThemedDialog` 有
   `Margin(20,16)`，取色器没有）。
2. 回写预览窗内容少时（1~2 处改动），按钮区与内容之间留大片空白——窗口高度是固定的。
3. 数据行默认折叠：用户第一眼看到的是 `QTableWidget 3 行 × 3 列`，不知道点开有内容。
   建议父节点标题带个数（如"3 行 × 3 列（6 项，点开查看）"），比默认展开更安全。
4. 树里 `QMenu` 的类别徽标显示「容器布局」（`Role=Menu` 映射到 Container）；
   可考虑单独给「菜单」类别，与菜单项（已映射为「按钮」）区分。
5. 分隔线节点也带 `▸` 字形（`IsAction` 一律加 ▸），而分隔线既不可展开也不是命令。

---

## OPT-018 窗口与属性面板的密度（别把用不到的段落一直摊开）

**状态：已完成（2026-10-26）**

**动机（用户直接反馈 + 实测）**：用户截图反馈"窗口用不到那么多，拉这么长干嘛"。
量了一下（离屏量 `GroupBox.ActualHeight`）：

```
按钮节点   面板总高 1064px   窗口可视约 600px   → 要滚 460px
表格节点   面板总高 1032px
富文本     面板总高 1021px
```

三段低频只读内容各占 90+ px，每次都摊在最下面：**说明**（讲解文字，看一遍就够）、
**源码定位**（多数时候只想瞄一眼行号）、**容器自身布局**（布局参数定一次就不动）。
常用的文字/颜色/几何被它们顶上去，反而要先滚。

**做法**

1. 给 PyQt 侧补 `NewCollapsibleGroup`（网页侧早就有，两边此前不一致）：
   `▸ 标题` 收起/`▾ 标题` 展开，一行属性都不少，只是默认收起。
2. 三段低频改为折叠：容器自身布局 / 源码定位 / 说明。
3. 窗口默认尺寸 `780×700` → `780×660`，最小 `760×650` → `720×560`。
4. **尺寸恢复改成双面夹取**：以前只 `Math.Max(650, h)` 夹下限，记住的尺寸过大
   （或换了小屏/投影）时窗口会超出可用桌面、底部状态栏被挤到屏幕外。现在上限取
   `WorkArea.Height * 0.85`、宽度 `WorkArea.Width - 40`。

**实测效果**

| 场景 | 改前 | 改后 |
|---|---|---|
| 按钮 | 1064px | **898px** |
| 表格 | 1032px | **866px** |
| 下拉框 | 1026px | **855px** |
| 富文本 | 1021px | **947px**（片段编辑器本身占 300px） |
| 主窗口 / 纯容器 / 图片 / 进度条 | 740~920px | 628~759px，**一屏放下** |

**验收**：`AllCheck` 57 项断言全过（折叠组的标题是 ToggleButton，`HasGroup` 要认
`ContentControl`）；`run_all` 22/22、`HostSmoke` PASS、`WebSmoke` PASS、
`dotnet build` 0 警告 0 错误。

**已知边界**：富文本（含多片段）与带大量属性行的控件仍需滚动——属性本来就多，
继续压只能靠折叠「标识」「几何」，那会让改布局时多一步展开。暂不做。

---

## OPT-019 空的「全部属性（高级）」+ 返回/放弃入口挪进图标栏

**状态：已完成（2026-10-26）**

### 1. 「全部属性（高级）」点了没反应（用户反馈）

**复现**：离屏取该折叠组的 `ToggleButton`，设 `IsChecked = true` → 状态确实变成 true、
`body.Visibility` 也确实变成 `Visible`，**但组高度 48px 一动不动**。

**根因**：兜底段是**空的**。像 `<h1>` 这种元素，每个属性都有固定归属（文字/字体/颜色/盒模型），
没有任何一行会落进兜底段。于是它是一个"标题能点、展开后一片空白"的空壳——
用户当然会觉得"点不开"。更糟的是「说明」里还写着"本例没有的属性在下方「全部属性」里仍可修改"，
指向一个空段。

**做法**

- 兜底段改为**有内容才显示**（`advanced.Content is Panel { Children.Count: > 0 }`），空则不挂进面板。
- 「说明 → 元素类别」的后半句改成按实际情况出：
  有兜底段时"…在下方「全部属性」里仍可修改"，没有时"…这个元素的属性都在上方段落里，没有需要兜底的"。
  （该行先建空的 `TextBlock` 引用，末尾再填文本——因为它要等兜底段填完才知道结论。）

**验收（补断言钉住）**：`<h1>` → 不摆空兜底段、说明文案一致；`checkbox` → 有兜底段、
排在最后、**点开后高度 48 → 215px**。`AllCheck` 60 项全过。

**PyQt 侧为什么没有这一段**：PyQt 面板里每个属性都有固定位置（文本/颜色/几何/外观…），
不存在"够不到"的属性，所以不需要兜底段。网页侧需要，是因为 HTML 属性太杂（任意 `data-*`、
`aria-*`、位置属性），固定段落装不下。

### 2. 返回工程库 / 放弃改动 挪进左侧图标栏（用户反馈）

标题栏里那个 `◀ 工程库 · 工程名` 的方框按钮太抢眼，而且"返回"和右侧一堆操作按钮混在同一行；
「放弃改动」更是被甩在标题栏最右端，离「保存修改」（左栏）很远，两个成对的动作被拆在两头。

**做法**

- 标题栏只留 `工程名` 纯文字（`TxtProjectName`，不可点），删掉包着它的 `BtnHome`。
- 左侧图标栏顶部新增「◀ 工程库」（`IconHome`，`Click="BtnHome_Click"`）。
- 「✕ 放弃改动」（`IconDiscard`）放在「💾 保存修改」正下方，成对；仍只在网页模式出现
  （PyQt 模式靠 Ctrl+Z 单步撤销，不需要整批丢弃）。
- 代码里 3 处 `BtnDiscardAll.*` 引用改到 `IconDiscard`，XAML 里旧按钮删除。

**验收**：`AllCheck` 的 `main-02-工作区空态` 截图中标题栏已是 `QS cope  未打开工程`，
左栏依次为 工程库 / 选择工程 / 启动注入 / 停止 / 重抓 / 拾取 / 保存修改（放弃改动在非网页模式隐藏）。

**已知边界**：改完没能编译进 `bin\Debug`——用户的 QScope 进程（PID 29732）正开着，锁着
`QScope.exe`/`QScope.dll`。语法与逻辑已用临时输出目录编译 + 离屏渲染验证（60 项全过），
但**运行实例要等用户关掉程序、重新 build 后才会更新**。

---

## OPT-020 工程卡片缩略图的圆角被直角盖掉（用户反馈）

**状态：已完成（2026-10-26）**

**现象**：卡片本身有 8px 圆角，但**顶部两个角是直的**——缩略图把圆角切成了直角，
在浅色缩略图（网页工程那种白底）上尤其明显。

**根因**：缩略图是 `Border` 里的**子元素** `Image`，而 `ClipToBounds="True"` 只会裁剪到
**矩形**边界，不认 `CornerRadius`。所以 `Border` 自己的背景是圆角的，里面的 `Image` 却从
四个角溢了出去，把圆角盖住。这是 WPF 的固定行为（`Border` 不裁剪子元素），不是样式没设。

**做法**：把 `Image` 换成 `Border.Background` 上的 `ImageBrush`（`Stretch=UniformToFill`，
`BitmapScalingMode=HighQuality`）——**背景会被 `CornerRadius` 裁剪**，子元素不会。
无缩略图时 `ImageSource` 为 null，仍显示底色 + 首字母占位，行为不变。

**验收**：离屏渲染工程库首页后，把卡片左上/右上角放大 5 倍看像素——两角都跟随卡片圆角
（`corner-left.png` / `corner-right.png`）。`AllCheck` 60 项断言全过。

**同一类坑（供以后参考）**：任何"图片/色块要塞进圆角容器"的地方都要用背景画（`ImageBrush` /
`VisualBrush`）或显式 `Clip` 成 `RectangleGeometry`，别指望 `ClipToBounds`。

---

## OPT-021 去掉键盘聚焦虚线（用户反馈）

**状态：已完成（2026-10-26）**

**动机**：Tab 键切换焦点时，控件外侧会画一个点数很多的**虚线矩形**（`FocusVisualStyle`）。
深色界面里这一圈虚框非常抢眼，而且本工具以鼠标操作为主，键盘导航是次要路径。

**做法（关键点：这东西不是继承属性）**

`FocusVisualStyle` 是 `Control` 上的依赖属性，**不会从 `Window` 往下传**。所以在 Window 上
设一次是无效的，只能按控件类型逐个给。改了两处：

1. `App.xaml` 里已有的 13 个样式（含 Keyed 的 `Btn` / `AccentBtn` / `TogglePick` /
   `IconToolBtn` / `GroupBoxStyle`，以及隐式的 `TextBox` / `CheckBox` / `ComboBox` /
   `ComboBoxItem` / `TreeViewItem` / `RadioButton` 等）各补一条
   `<Setter Property="FocusVisualStyle" Value="{x:Null}"/>`；
2. 界面用到、但此前**没有隐式样式**的类型（`Button` / `ToggleButton` / `ListBoxItem` /
   `TabItem` / `Slider` / `RepeatButton` / `MenuItem`）新增"只设这一条"的隐式样式，
   其余外观仍走主题默认（隐式样式没设 `Template`，不会改变控件长相）。

`TextBox` 获得焦点时的**粉色下划线动画**（模板里 `FocusLine` 的 `ScaleX` 动效）是有意设计
的焦点反馈，保留不动——要去的只是那圈虚框。

**验收**：离屏把控件真的建出来、走一次 `Measure/Arrange` 让样式解析，再读
`FocusVisualStyle` 是否为 `null`：`Button` / `ToggleButton` / `TextBox` / `CheckBox` /
`ComboBox` / `Slider` / `ListBoxItem` **全部为 null**。`AllCheck` 67 项断言全过；
`run_all` 22/22、`HostSmoke` PASS、`WebSmoke` PASS、`build` 0 警告 0 错误。

**已知例外**：`RadioButton` 的隐式样式里确实写了这条 Setter，但运行时读到的仍是主题默认值
（原因未查明，疑似主题样式优先级）。界面上**没有任何 `RadioButton`**（`grep` 为 0），
实际影响为零，故未深挖；若以后用到单选框，需要在实例上直接写
`FocusVisualStyle="{x:Null}"`。

---

## OPT-022 全面检查（并把界面离屏检查落到仓库里）

**状态：已完成（2026-10-26）**

### 检查结果

| 项 | 结果 |
|---|---|
| `dotnet build -c Release` | **0 警告 0 错误**（此前只验证过 Debug，而发布用 Release——这是个盲区） |
| `run_all` | 22/22 |
| `HostSmoke` | PASS |
| `WebSmoke` | PASS |
| `ViewportSmoke` | PASS |
| `WebAcceptance` | PASS（节点 46 / 源码可定位 46） |
| 调试残留（`Console.WriteLine` / `MessageBox` / `TODO` / `FIXME`） | 无 |
| 悬空引用（`BtnHome` / `BtnDiscardAll`） | 无（`BtnHome_Click` 被新入口复用） |
| 行尾一致性 | 工作区 CRLF / 仓库 LF（`.gitattributes` 的 `* text=auto`），与未改动文件一致，**不是污染** |

### 顺带解决：验证资产没落地

前几轮做的"离屏渲染全部界面"的检查工具一直放在 `%TEMP%`，等于**只有我知道它存在**，
下次谁改界面都不会跑到它。已迁移到 `tests/UiSmoke/`：

- `UiSmoke.csproj` 引用主壳；`Program.cs`（渲染/断言框架）、`ScenesQt.cs`（PyQt 面板与树）、
  `ScenesWeb.cs`（网页面板与弹窗）、`Measure.cs`（分组高度测量）；
- 已加入 `QScope.sln`；
- `start.bat ui-smoke` 入口（纯 ASCII + CRLF，与其它子命令同形）；
- README 文件表与基线补上（67 项 PASS / 35 张图）。

**它守的是什么**：单元测试只能证明"数据对"，证明不了"面板长这样"。这一轮它抓到的都是
后者——空的兜底段、兜底段排在最前、只读行变成输入框、卡片圆角被直角盖掉。

### 发现但未修的（按严重程度）

1. **8 个 `Visibility="Collapsed"` 的死按钮**（`BtnBrowse` / `TxtWorkdir` / `TxtPython` /
   `BtnStart` / `BtnStop` / `BtnRefresh` / `BtnPick` / `BtnSaveAll`）：早期标题栏工具栏方案
   的遗留，实际交互早已搬到左侧图标栏，但代码里的 `SyncModeButtons` 仍在同步它们的
   `IsEnabled`。不显示、不影响功能，但读代码的人会困惑"到底哪个按钮是真的"。
   **清理需要动状态同步那一批代码，风险大于收益，留待单独一轮。**
2. **数字输入框偏窄**（宽度 70）：`600 ▲` 这种四位数就开始挤，`1280` 更明显。
3. **空值输入框没有占位提示**：`字体` 行为空时只剩一条很淡的下划线，看起来像"控件没出来"
   （实测像素确认控件在，只是深色主题下空框不显眼）。

### 待办（不属本轮）

版本号仍是 `1.0.0`（本轮是能力新增，发布前应升 `1.1.0`）；`dist/` 还是 10-13 的旧包；
23 个文件未提交；真实工程验收（`accept-pyqt`）在本次改动后尚未跑过。

---

## OPT-023 标题栏下方的菜单栏 + 关于 / MCP / 快捷键三个窗口

**状态：已完成（2026-10-26）；MCP 仅界面，服务端待实现**

**动机**：功能全散在左侧图标栏和标题栏按钮上，找东西靠记位置；缺"关于"与"MCP 接入"入口。

**做法**

- **菜单栏**：`工程 / 运行 / 编辑 / 视图 / 工具 / 帮助`，覆盖现有全部功能。
  实现上把标题栏和菜单栏塞进同一个 `DockPanel`（Row 0 内上下叠），**不动顶层 Grid 的行定义**，
  避免牵一发动全身。
- **菜单只做入口**：逻辑全在原有按钮处理器里；能用的项直接
  `IsEnabled="{Binding IsEnabled, ElementName=BtnStop}"`，保证"能点的就是真能用的"。
- **深色菜单样式**：WPF 默认菜单是浅色的，之前卡片的右键菜单就是系统白框。这次补了
  `Menu / ContextMenu / MenuItem / MenuSeparatorStyle` 四套模板（顶级项 Popup 向下开、
  子菜单向右开、勾选标记、禁用态、hover 高亮、圆角 + 阴影）。
- **三个窗口**：`Views/ModalShell.cs`（公共外壳）+ `AboutDialog` / `McpDialog` / `ShortcutsDialog`。
  关于页照 skill 的 about 口径：图标 + 名称 + 版本胶囊 → 一句话 → 许可 → 运行环境/第三方 → 联系方式。
- **真实现了 `F5`（重抓）与 `Ctrl+P`（拾取）**：菜单里写了快捷键就必须真的响应，
  否则比不写更恼人（写之前逐个核过代码）。
- `UndoLastChange()` 从 `PreviewKeyDown` 的 lambda 里抽出来，Ctrl+Z 与菜单共用一条路径。

**MCP 的边界**：窗口里如实写着"服务端尚未实现"，并列了规划工具
（`get_tree` / `get_node` / `set_property` / `screenshot` / `save_patch`）与客户端配置模板。
不做成"点了没反应的开关"，也不假装能用——真要接，得先定 IPC（主壳现在的 stdin/stdout 是给探针的）。

**验收**：`UiSmoke` **74 项全过**（新增 7 项：菜单存在 / 六分类齐全 / 无空菜单 /
关于窗口内容 / MCP 标注未实现 / MCP 工具与配置 / 快捷键真实性）。离屏渲染出
`dlg-10-关于`、`dlg-11-MCP`、`dlg-12-快捷键` 三张图并逐张看过排版。

**已知边界**：菜单项的子菜单展开是 Popup，`RenderTargetBitmap` 截不到展开态，
只能验证菜单栏本身与"结构完整（无空菜单）"。

---

## OPT-024 第二轮全面检查（菜单落地后）

**状态：已完成（2026-10-26）**

六套回归全绿：`Release` 编译 0 警告 0 错误、`run_all` 22/22、`HostSmoke` PASS、`WebSmoke` PASS、
`ViewportSmoke` PASS、`WebAcceptance` PASS（46 节点）、`UiSmoke` 74/74。

**核查项**：菜单 Click 全部转发到原有按钮处理器（与左侧图标栏同一模式，无 sender 依赖风险）；
无调试残留；README 菜单章节与 §八 待办已同步（MCP 服务端列入待办）。

**本轮修掉**：属性面板数字输入框偏窄——字号框 70→80、最小/最大尺寸框 60→76，
四位数（如 1280）配 ▲▼ 箭头不再溢出。

**遗留（明确不并入本轮）**：
1. 空值输入框无占位提示——要做需给 TextBox 自定义模板，单独立项。
2. 8 个 `Collapsed` 死按钮清理——需动 `SyncModeButtons` 状态同步，风险大于收益。
3. QScope 版本号 1.0.0 → 1.1.0（发布时一并做）；26+ 文件未提交。

---

## OPT-025 MCP 服务端落地（OPT-023 的延续；第二轮补齐写回与网页快照）

**状态：已完成（2026-10-26）**

**架构（文件协议，同家族 B/C 口径）**：主壳每次抓树后把快照序列化写到
`%TEMP%\qscope-mcp\tree.json`（临时文件 + rename；`ReferenceHandler.IgnoreCycles`
防止 LinkNode 建立的 Parent 回指），MCP 服务端只读文件——**不开端口、不加管道**。

- 服务端：`agent/mcp_server.py`（约 160 行，纯 Python 标准库），MCP stdio 逐行 JSON-RPC，
  实现 initialize / tools/list / tools/call；随 `agent/` 目录一起分发（publish 自动带上）。
- 工具（只读闭环）：`get_tree`（可按 cls / 文字过滤）、`get_node`（按 id / objectName）、
  `get_meta`（快照元信息）。
- 总开关：`settings.McpEnabled`，关掉后主壳不导出，客户端读不到新数据。
- 受控边界：`set_property` / `save_patch` 是写回类，需要主壳反向通道（轮询 cmd 文件），
  待定——本轮不做半成品。

**第二轮补齐（同日）**：

- **写回类工具**：`set_property`（仅 PyQt，直发 SET 命令）与 `save_patch`（PyQt 走保存流程需先
  选中控件；网页走 `_web.SaveAll()`）。反向通道 = 服务端写 `commands\cmd-<uuid>.json`、
  主壳 DispatcherTimer 1 秒轮询执行、结果写 `result-<uuid>.json`（server 最长等 12 秒）。
- **网页模式快照**：`PullTreeAsync` 里导出同一个 `tree.json`（`mode=web` 区分 schema）。
- 工具清单状态：五个 ✅，`screenshot` ⚠ 待实现（探针需新增截图命令，无现成通道）。

**验证**：手测 initialize / tools/list / get_meta / get_tree(cls 过滤) / get_node(objectName) /
save_patch（无主壳时正确超时并给出人话提示）全部正确；`UiSmoke` **75 项全过**（MCP 断言已同步为
真实能力）。`Debug`/`Release` 均 0 警告 0 错误。

**遗留**：`screenshot`（需探针新增截图命令）；网页模式的 set_property（当前写回仅 PyQt 直接支持）。

---

## OPT-026 htsj 遥测植入（提交 c58e846）

Services/Telemetry.cs：start / heartbeat(60s) / exit(up+feat) 三类事件，脱敏（MAC+卷序列号
SHA256 前 16 位、计算机名前 5 位、IP 前三段），失败全静默，HTSJ_DISABLE=1 可关。
功能埋点 11 处。HostSmoke +5 脱敏断言（113 项）。

## OPT-027 圆角编辑器：PyQt + 网页双侧支持（提交见 git log）

- **PyQt**：面板「外观」组新增「圆角」行 → `SET:...:radius:N` → 探针 `_style_override(w,
  "border-radius", Npx)`（与颜色/字号同一条 QSS 注入通道）→ PATCH 回写
  （source_patch 的 style_props + build_css_extra 加 radius 分支）；当前值由 serializer
  从控件 QSS 正则解析上报。
- **网页**：probe.js 样式快照加 `br`（computed borderRadius）→ WebStyleInfo.BorderRadius →
  面板「盒模型」组加「圆角」行（CSS 属性名 border-radius，白名单 395 行早已包含）。
- UiSmoke 断言：qt 按钮面板 / 网网页盒模型组都出现「圆角」行（77 项全过）。
- ⚠ PyQt 窗口圆角是 Qt 系统级限制（矩形窗口），不支持；网页四角独立值待加。

## OPT-028 属性编辑缺口清单（用户问"还有哪些没有"，盘点）

**网页模式缺**：opacity（白名单已有、缺面板编辑器）、background-image、border 宽/色/样式、
z-index、cursor。
**PyQt 缺**：窗口透明度（setWindowOpacity，仅窗口）、可见性切换（setVisible 树节点上直接改）、
背景图路径。
**状态样式（OPT-029 已做 PyQt 侧）**：hover 背景文字 / 滚动条宽度滑块轨道；网页模式 :hover
需要注入 <style> 标签 + CSS 追加回写（OPT-030）。
**通用缺**：复制/粘贴样式（把 A 控件的样式套到 B）、多选批量修改、重命名 objectName
（改了会破坏源码引用，需谨慎设计）。
**不可能做**：PyQt 窗口圆角（Qt 系统级限制）。

**2026-11-03 核实**：上面这份盘点已经过期，逐条对过代码后实际只剩两项——

- 网页侧五项（opacity / background-image / border / z-index / cursor）由 OPT-045 补齐；
- PyQt 侧窗口透明度、可见性、图片路径编辑器（`MainWindow.Props.cs` 的 `pixmapPath`
  + 文件选择框）都已落地；
- 复制 / 粘贴样式由 OPT-048 补齐，且走的是普通改属性通道，照样能撤销和回写；
- **多选批量修改（2026-11-03 已否决）**：用户把产品边界定成「点哪里改哪里」，
  不做跨控件批量套用。技术上也不划算——树一改多选，就要处理「部分控件不支持该属性」、
  撤销粒度（一次改 N 个算一步还是 N 步）、两种模式选中模型同步，换来的只是少点几次。
- **重命名 objectName（2026-11-03 已否决）**：先按「最小安全版」实现过一版并跑通了
  （只改 `setObjectName("…")` 字面量、引用位置只列清单不改、20 项断言），随后**按用户判断撤回**
  （`git revert`，实现见 `632d754`，撤回原因见下）。用户原话：「没什么用还容易出错」。

  撤回的技术依据（不是"改不动"，是"改不干净"）：这个名字的引用面比能扫到的宽得多——
  本工具只能覆盖 `.py` 里的字符串字面量和 `.qss/.css` 的 `#id`，而 `getattr(self, "x")`、
  字符串拼接、配置文件里的名字、其它语言写的脚本统统扫不到。于是"改名"交付给用户的
  是一个**看起来完成了、实际要自己去核对引用**的半成品；而漏改一处的后果是控件还在、
  样式静默失效，比直接报错更难查。收益（少去 IDE 改一处）与风险不成比例。

  **替代路径**：改名属于代码重构，交给 IDE 的「重命名符号」（VSCode F2，带跨文件引用分析）
  更准也更安全。本工具在这件事上只保留只读展示，让人能复制名字即可。

---

## OPT-031 MCP 接入窗口给错启动命令（P0，已修 2026-10-27）

**现象**：窗口里那行「启动命令」写的是 `QScope.exe --mcp`，而宿主 `App.OnStartup` 不解析
任何命令行参数——全仓只有这一处出现 `--mcp`。配置里的路径还是硬编码的
`C:\QScope\agent\mcp_server.py`。README 又明确让用户「去那个窗口复制配置」，
于是按文档走的人 100% 连不上，还会以为工具坏了。

**根因**：OPT-025 定型为「独立 Python 进程」后，接入窗口的文案停留在更早的
「主程序内置 MCP」设计稿上。

**改法**：`McpDialog.Build/Show` 增加 `agentDir` / `pythonExe` 参数（默认值仍在内部
用 `ProbeSession.LocateAgentDir()` 解析），启动命令与 `mcpServers` 配置在运行时按真实
安装位置生成并做 JSON 转义；agent 目录缺失时状态条变红并给出可执行的修复建议。
`MainWindow.MenuMcp_Click` 传入 `_agentDir` 与 `_pythonExe ?? FindGlobalPython()`。

**验收**：`UiSmoke` 三条 MCP 断言（12 个工具、配置含 `mcp_server.py` 与 `mcpServers`、
工具清单含 `get_tree`）全过，77 项 PASS。

---

## OPT-032 git 自动提交：默认关 + 只提交本次文件 + stderr（P0，已修）

四个问题叠在一起：

1. `GitAutoCommit` 默认 `true`，且全仓**没有任何 UI 能关**（只有一处读取）；
2. `git add -u` 是**整仓暂存**，用户正在写的业务代码会被一起提交，提交信息却是
   「QScope: 界面改动回写」——类注释写的「只提交本次改动的文件」与实现不符；
3. `Run()` 里 `output += errTask...` 写在 `return` 之后（CS0162），git 的错误几乎全走
   stderr，导致失败诊断恒为空字符串；
4. `_cached` 字段声明了却从不用（CS0169），每次保存都要重新 `where git` 两次。

**改法**：默认值改 `false`；「工具 → 保存后自动提交到 git」提供勾选态开关（`SubmenuOpened`
时与 settings.json 对齐，点击即落盘）；`CommitChangedFiles` 增加 `files` 清单参数，
`git add -- <paths>` + `git commit -m msg -- <paths>`（带 pathspec，暂存区里其它内容不会被带走）；
`files` 为空时保留旧的 `add -u` 行为供测试/手工调用；`Run()` 改为先起两个异步读、再
`WaitForExit(timeout)`、最后拼接 stdout+stderr；`_cached` 改成按 `GitExe` 配置键控的
真实缓存（顺带省掉每次保存 2~3 个 `where` 进程）。

**宿主调用点**：`ShowPatchDialog` 里从 `patch.MultiFiles` / `patch.File` 取真实文件清单传下去。

**验收**：`HostSmoke` 新增 2 项断言（「只提交清单里给的文件」「清单外的改动留在工作区」），
git 相关 5 项全过。

---

## OPT-033 残留进程匹配收紧：全局解释器不再算证据（P0，已修）

`ProbeCleanup.CommandLineMatches` 的兜底条件是「入口名命中 + （工程路径 或 解释器路径）命中」。
`C:\Python311\python.exe` 是全局共用的：两个入口都叫 `main.py` 的工程，
在工程路径因斜杠形态/8.3 短名对不上时，会落到解释器这条弱判据 → `Kill(entireProcessTree)`，
用户另一个正在跑的程序连带未保存数据一起没了。

**改法**：解释器这条必须满足「解释器位于工程目录之内」（venv 的典型布局）才算数；
全局解释器 + 不同工程目录一律不动。宁可留一个残留进程让用户手动关。

**验收**：`HostSmoke` 新增「全局解释器 + 别的工程目录 → 不命中」；原有的
「相对入口 + 工程内 venv 解释器 → 命中」仍然通过（7 项匹配断言全绿）。

---

## OPT-034 APPLY 失败不再伪装成"超时" + 备份目录防碰撞（P1，已修）

**APPLY**：`handle_apply_patch` 整体没有 try。源码编码被外部改过（`UnicodeDecodeError`）、
文件被占用（`PermissionError`）、磁盘满，都会冒泡到 `poll_commands` 的兜底 except，
日志变成 `cmd 'APPLY' error: ...`；而宿主等的是 `APPLY_` 前缀，匹配不上 → 5 秒后报
「APPLY 超时未收到结果」。用户看到的是超时，真实原因藏在日志里，然后反复重试。
改法：拆出 `_apply_patch()`，外层 `handle_apply_patch` 兜住一切异常并落 `APPLY_FAIL:`。

**备份**：`backup_before_write` 的目录名是「时间戳(毫秒) + 文件基名」，同一毫秒内备份
两个同名文件（`ui/main.py` 与 `tools/main.py`）会互相覆盖，回退时把内容写到错误位置。
改法：目录名插入原路径的 SHA1 前 8 位。

**验收**：`run_all` 22/22（含 `test_writeback_adversarial` 87 项，覆盖备份目录断言）。

---

## OPT-035 MCP 命令通道加会话令牌（P1，已修）

命令目录 `%TEMP%\qscope-mcp\commands` 是本机任何进程都能写的，只靠「文件出现就执行」，
别的程序（或上一会话遗留脚本）丢一个 JSON 进来就能让 QScope 执行 `stop_app`
（用户正在跑的目标程序被关掉，未保存数据丢失）或 `open_in_editor`。

**改法**：主壳启动时生成 16 位会话令牌，随 `tree.json` / 网页快照一起导出；轮询时逐条校验，
不匹配一律不执行并回一条可指导下一步的话（「QScope 可能重启过，请重新抓树」）。
`mcp_server.py` 从快照读令牌并随命令下发；快照里没有令牌时给明确提示而不是傻等。

**边界（写清楚，别夸大）**：本机进程只要读得到 `tree.json` 就能读到令牌——这是文件协议的
固有上限。真正的安全边界是 `save_patch` 的确认弹窗（写源码必须人手点一次）。
令牌解决的是"盲写/误写"，不是"本机提权"。

---

## OPT-036 杂项：Ctrl+Z、心跳、进程查询死锁、编译警告、基线（P1/P2，已修）

- **Ctrl+Z**：原来只排除属性面板里的 TextBox，在搜索框里按 Ctrl+Z 会撤销一次界面改动，
  还把事件标记为已处理、吃掉输入框自己的文本撤销。改为「焦点在任何文本输入控件
  （TextBox / PasswordBox / RichTextBox / 可编辑 ComboBox）都不拦截」。
- **遥测心跳**：60 秒 → **15 分钟**（`HeartbeatMs` 常量）。调试工具会长时间开着，
  一小时 60 次请求对"有没有人在用"这个目的纯属浪费。只降频，不加首启弹窗（用户明确要求）。
- **进程枚举死锁**：`QueryPythonProcesses` 声明了 `RedirectStandardError` 却从不读，
  且 `ReadToEnd()` 排在 `WaitForExit(5000)` 之前 —— 超时形同虚设，WMI 损坏的机器上
  「启动注入」会永久卡住。改为两个管道都先起异步读、`WaitForExit` 有上限、
  超时返回 `TimedOut` 并写一行日志（KillExisting 据此跳过残留清理，不影响启动）。
- **编译警告清零**：上面几项修完，`GitIntegration` 的 CS0162/CS0169 与 `Telemetry.SendOverride`
  的 CS0649 一并消失；`SendOverride` 同时接进 `SendAsync`（有替身就不走网络），
  从"声明了没人用"变成真的可用测试口。Debug / Release 均 **0 警告 0 错误**。
- **`ApplicationHighDpiMode`**：确认是 WinForms 的 MSBuild 属性，纯 WPF 工程里无效；
  **保留但加注释说明**（没有实测移除后的 DPI 行为，不为零收益冒行为风险）。
  MCP screenshot 高 DPI 偏移的根因仍在这里，见 OPT-037。
- **README 基线**：HostSmoke 108 → **119**（本轮 CSS 断言再 +3 → 122），UiSmoke 75 → **77**，
  并注明上一版「0 警告」声明与当时实际的 6 个警告不符。

---

## OPT-037 MCP screenshot 高 DPI 偏移（已完成 2026-10-27）

`McpScreenshot` 原来用 GDI `CopyFromScreen(node.ScreenX, ...)`：Qt 报的是设备无关像素，
GDI 吃物理像素，125%/150% 缩放下截出来的是偏移且裁切的区域；窗口被遮挡时还会拍到别人的画面。

**改法**：探针新增 `SHOT:<hexid>:<out_path>` 命令，用 `QWidget.grab()` 渲染
（DPI 天然正确、后台窗口也能截），宿主只等文件落地；成功/失败都回
`SHOT_OK:` / `SHOT_FAIL:`，不靠猜。
`McpScreenshot` 里 1.5 秒的上限是刻意压的：它跑在 UI 线程（MCP 轮询就是 DispatcherTimer），
最坏冻 1.5 秒，比让 AI 拿到一张错位图强。

**验收**：`e2e_injection.py` 新增两条断言（PNG 尺寸 == 树里的 w/h；不存在控件必须回 `SHOT_FAIL`），
实跑产出 100×30 与控件一致。

## OPT-038 每秒读一次 settings.json（已完成 2026-10-27）

`PollMcpCommands` 每 tick 都 `AppSettings.Load()`，而 `SettingsPath` 的 getter 里带
`Directory.CreateDirectory`。commands 目录一旦被创建过（用过一次 MCP 就会），
此后每个会话都是 1 秒 1 次「建目录 + 读文件 + 反序列化」，常驻。

**改法**：`McpEnabledCached()`——只 `stat` settings.json 的 `LastWriteTimeUtc`，
变了才重新解析。用户改开关时文件 mtime 立刻变，下一次轮询就生效，行为等价、开销降到一次 stat。
注意刻意不走 `AppSettings` 的路径属性（那个 getter 自己会 CreateDirectory）。

## OPT-039 Web 模式只吃静态目录（已完成 2026-10-27）

`WebBridge` 原来只用 `SetVirtualHostNameToFolderMapping` 映射本地文件夹，页面从文件协议加载。
依赖 dev server 的工程（Vite / Next / 带 import map 的模块化项目）连**加载**都可能失败，
不只是"不能回写"——等于整块网页模式对现在的主流工程不可用。

**改法**：新增「工程 → 按网址打开（dev server 只读）…」。
`WebBridge` 拆出 `EnsureInitializedAsync` + `OpenUrlAsync`（不做目录映射，直接 `Navigate`）；
`WebModeController` 引入 `_url` / `IsActive` / `CanRecordSourceChanges` 三个概念：
树、属性面板、实时改、拾取、撤销全部照常，**只有"记录改动 + 回写源码"被关掉**——
页面是服务端渲染出来的，跟磁盘上哪个文件对应只能靠猜，猜错就是写坏别人的工程。
这种会话不进工程库（`ProjectRecord.Path` 为空，`ProjectStore.Save` 会跳过），
工具栏保存按钮显示「只读会话」而不是灰着一个看不懂的按钮。

**顺带**：`QSCOPE_WEBVIEW_DATA` / `QSCOPE_WEBVIEW_ARGS` 两个环境变量可覆盖 WebView2 的
数据目录与启动参数（绿色版携带配置；远程桌面里 GPU 进程易崩，需要 `--disable-gpu`）。

**验收**：`WebSmoke` 用进程内极简 HTTP 服务（`TcpListener`，避开 HttpListener 的 URL ACL 限制）
起一个真实页面，走 `WebBridge.OpenUrlAsync` 打开并断言三件事：探测脚本注入成功、
DOM 能枚举出页面元素、实时改在只读会话里仍然生效。171 项 PASS。

## OPT-045 网页属性缺口：opacity / z-index / cursor / 边框（已完成 2026-10-27）

这四项以前只在 computed style 里"看得到"、面板改不了，而"半透明遮罩 / 被压住的弹层 /
点不动的按钮"恰恰只能靠它们判断。`SETTABLE` 里 `opacity` 早就有了，缺的是入口。

**改法**：`probe.js` 样式快照补 `op / z / cu / bw / bs / bc`；`SETTABLE` 补
`z-index / cursor / border-width / border-style / border-color`；面板在「盒模型与外观」组里
加 5 行（边框宽+线型、边框颜色、透明度、层级、鼠标指针）。
新增 `MakeChoiceCombo`（标签→CSS 值映射，当前值不在列表里时追加「当前：xxx」，避免下拉显空）。
`MakeNum` 增加 `unit` 参数：`z-index` 是纯数字，写 `10px` 会被浏览器忽略。

**背景图**（同日补）：渐变是这块最常见的需求（渐变色块、半透明遮罩），
`background-image` 进白名单 + 面板一行输入框。`url()` 也能填，但**图片路径不会自动改写**，
只能按页面相对位置写——这点写在 ToolTip 里，不让人以为工具有魔法。

**分寸**：`border-width/style/color` 是四边简写，面板就是「四边统一」，不假装能分边改。

**验收**：`WebSmoke` +10（真实浏览器里逐项改、读 computed 校验生效；`display` 仍必须被白名单拒；
非法 `background-image` 必须回 invalid；新增属性同样能写进 style）。173 项 PASS。

## OPT-046 日志每行一次全量重排（已完成 2026-10-27）

`AppendLog` 每行都 `TxtLog.AppendText` + `TxtLog.LineCount`（O(n)）+ 超限时整段 `Split/TakeLast`
重排。探测一个日志刷屏的目标程序（服务端类程序一秒几十上百行）时，UI 线程会被这些重排吃掉。

**改法**：改成 150ms 合批——行先进队列，定时器一次 `AppendText` 一整批；行数由计数器维护
（不再问 `LineCount`）；裁剪只发生在超限时（约每 100 行一次）。状态栏仍然逐条实时更新，
日志框延后一个刷新周期；日志窗口打开前先 flush 一次，不会漏最后几行。

## OPT-047 MCP 快照导出/轮询失败全静默（已完成 2026-10-27）

`ExportMcpSnapshot` / `PollMcpCommands` 都是 `catch { }`：快照没导出、轮询挂了，界面上一点痕迹都没有，
用户只会说"客户端读不到树"，然后没法反馈任何有用信息。

**改法**：`WarnMcp(tag, msg)` 按 tag 只提示一次（不能每帧刷屏，也不能一声不响），
三类失败各一个 tag：导出 Qt 快照 / 导出网页快照 / 命令轮询。

## OPT-040 CSS 注释/字符串里的 `}` 截断规则块 + 回写缺结构闸门（已完成 2026-10-27）

**现象**：`CssPatcher.FindMatchingBrace` 按字符硬数括号，不跳注释与字符串。

```css
.card {
  color: red; /* 旧写法: } */     ← 这个 } 被当成规则块结尾
  padding: 4px;
}
```

后果有两层，都不报错：往这条规则里写声明会**插进注释中间**（改动静默失效，用户以为保存成功）；
解析指针还会落在注释尾巴上，把后面每条规则都误读成一条，导出区间整体错位。
`content: "}"`、`url("data:...{...}")` 同理。

**改法**：
1. `FindMatchingBrace` 跳过 `/* */` 与引号字符串（含转义），注释未闭合时返回 -1
   （结构不可信 → 上层回退内联，宁可少改不乱改）；
2. 新增 `CssPatcher.ValidateStructure(css, original)` 作为 CSS 侧的「ast.parse」：
   括号数量差值与原文一致、原文配平时扫描深度不得为负。`WebPatcher.Apply` 在写 `.css`
   之前调用它，不过就拒绝写入并说明原因。

**验收**：`HostSmoke` +3 断言（注释里的 `}` 不截断、字符串里的 `}` 不截断、结构闸门拒绝被切开的规则）。

## OPT-041 CI 提交闸门（已完成 2026-10-27）

22 个 Python 回归 + 解决方案构建此前全靠人记得跑，仓库没有任何 `.github`。
新增 `.github/workflows/ci.yml`：`windows-latest` + .NET 8 + Python 3.12，
`dotnet build -c Release -warnaserror`（把「0 警告」从文档口号变成硬失败）+ `python tests/run_all.py`。

**为什么不含 HostSmoke / WebSmoke / UiSmoke**：它们要真实桌面会话与 WebView2，
托管 runner 没有可靠保证。留在本地 `start.bat smoke / web-smoke / ui-smoke`。
写清楚这一点比塞进去然后时红时绿要好。

## OPT-048 复制 / 粘贴样式（已完成 2026-10-27）

**动机**：「把 A 的外观套到 B 上」是设计迭代里最常做的动作，之前只能逐项重填。

**做法**：`编辑 → 复制样式 / 粘贴样式`。剪贴板只存与模式无关的 (key, value) 对，
复制时各自从自己的模型读，粘贴时各自翻译成自己的命令：
- PyQt → 新增探针命令 `SETMANY:<hexid>:<json>`，一次应用多条、**只重抓一次树**
  （逐条 SET 会把 N 次全树 dump 排在 UI 线程上；200 控件约 0.13s/次，粘十几项就卡一秒多）。
  每一项仍单独记 undo 与 user_changes，Ctrl+Z 与源码回写行为与逐条改完全一致。
- 网页 → `WebModeController.PasteStyleAsync`，复用 ApplySet，所以粘贴出来的样式
  **一样进改动记录、一样能保存回源码**。

**分寸**：只复制外观，**不复制尺寸与边距**——把 40×24 和 8px 边距一起搬过去不是"样式像"，
是把布局也搬了，多数时候是破坏。

**验收**：`e2e_injection` 新增 SETMANY 断言（一次应用 fg + fontSize，树里两项都变）。

## OPT-049 fg/bg 读写不同源（已完成 2026-10-27）

**现象**：面板「文字颜色」写的是 QSS（`_style_override` → `color:`），但序列化器上报的 `fg`
只从 **QPalette.WindowText** 读。于是改完颜色、下一帧树刷新后面板又跳回原色——
读和写不是同一个来源。做「复制样式」时这个坑更明显：复制到的会是调色板里的旧色。

**改法**：序列化器优先从控件 QSS 里取 `color` / `background-color`（只认 `#hex`，
解析不了才回落调色板）。只认 #hex 是刻意的：命名色与 `rgb()` 解析不可靠，宁可不认也别显示错。
序列化器原本就有从 QSS 解析 `border-radius` 的先例，口径统一。

**验收**：`e2e_injection` 断言 SETMANY 改完 `fg` 后，树里读回的就是 `#FF0000`
（改之前这里会读回调色板原值）。

## OPT-028 PyQt 侧：可见性切换 + 窗口透明度（已完成 2026-10-27）

**运行时**：`visible` 探针早就支持；`windowOpacity` 新增——**非顶层窗口直接抛错拒绝**，
因为 Qt 对子控件会静默忽略，但 `user_changes` 照记不误，保存时就会往子控件上写一行无效的
`setWindowOpacity`。拒绝发生在记账之前，垃圾进不了补丁。

**回写**：`windowOpacity` 走 `simple_setters` 通用机制（替换参数 / 缺失则插入），
值转换单独走 `round(float(v), 2)`——通用 `int()` 分支会把 0.85 截成 0。
`visible` **没有**加进 simple_setters：它已有专属分支（处理 `setVisible`/`setHidden`
与语义翻转），再加词条会插两遍——这个重复是 `test_visibility_opacity.py` 抓出来的
（第一版 P1 里「可见性（新增）」出现两次，第二次回写时又各替换一行，最终两行 setVisible）。

**面板**：可见性从只读行升级为复选框（复用 `MakeStyleCheck`），隐藏后的行为写在 ToolTip 里
（树默认过滤会把它藏起来，面板保持选中即可改回）；窗口透明度仅顶层窗口显示，
0.00–1.00 与 Qt 语义一致，▲▼ 步长 0.05。

**背景图**：PyQt 侧不做专门 UI——QSS 的 `background-image` 对普通 QWidget 不渲染
（Qt 需要自绘），做出来就是"看起来能用的假功能"；有自绘需求的工程本就要写 paintEvent。
面板的样式覆盖编辑器可以手写，不挡路。

**验收**：`tests/test_visibility_opacity.py`（新，run_all 自动收集：插入/替换/不叠加行/小数保真）；
`e2e_injection` +3（SET visible:0/1 树回显、SET windowOpacity:0.85 窗口回显）。

## 悬浮层细节 1.3.12（2026-10-28，用户截图）

1. **删掉卡片的 ToolTip**：悬停时 ToolTip 和悬浮放大层同时弹出，ToolTip 正好压在预览中央
   （用户截图里那块黄色大提示）——卡片不再设 ToolTip，说明文字本来就在悬浮层顶部。
2. **色板改长条色块**：原来一行三个 hex 太挤，改为「色板」+ 132×14 的长条，
   内部三列均分展示主/辅/底色（加 1px 半透明白边，浅色段在深底上也有边界）。
   `Leader` 拆成 `Leader`（文字）与 `LeaderContent`（任意元素），色板走后者。

**版本 1.3.11 → 1.3.12**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 悬浮层细节 1.3.12（2026-10-28，用户截图）

1. **删掉卡片的 ToolTip**：悬停时 ToolTip 和悬浮放大层同时弹出，ToolTip 正好压在预览中央
   （用户截图里那块黄色大提示）——卡片不再设 ToolTip，说明文字本来就在悬浮层顶部。
2. **色板改长条色块**：原来一行三个 hex 太挤，改为「色板」+ 132×14 的长条，
   内部三列均分展示主/辅/底色（加 1px 半透明白边，浅色段在深底上也有边界）。
   `Leader` 拆成 `Leader`（文字）与 `LeaderContent`（任意元素），色板走后者。

**版本 1.3.11 → 1.3.12**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 悬浮层补充标注 + 收窄 + 新动效 1.3.11（2026-10-28）

1. **标注从 3 条加到 5 条**：标题 / **容器（radius.lg + 背景色）** / 正文 / 按钮 /
   **色板（主·辅·底三色汇总）**。容器与色板指向预览右上/右下角（早先指向左上角会让
   长虚线横穿整个预览）。
2. **窗口收窄**：画布 640 → **560**（预览 320 + 标注区 240），右侧不再留大片空白；
   标注文字宽按 `canvasW - textX - 8` 计算，不会裁切。
3. **动效改成"从缩略图处放大，右侧延伸出标注"**：
   - shell 整体淡入 120ms + 0.96→1（160ms）
   - **预览先 scale 0.9→1 弹入（200ms）**
   - 5 条标注**按 70ms 间隔依次淡入**（140/210/280/350/420ms 起）
   - 用"逐条淡入"而不是"宽度裁剪"：线要跨到预览内部坐标，裁剪方案会把起点裁掉。
4. **测试**：动画在离屏环境不推进（标注停在 Opacity=0），截图前手动把标注组置为可见
   （只影响测试渲染）。断言更新为"五条引导线 + 五类标注齐全"→ UiSmoke **95 项**。

**版本 1.3.10 → 1.3.11**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 悬浮层修复 1.3.10（2026-10-28，用户截图：透明 + 指向错误）

**两个根因**（都出在"两个容器并排"的布局上）：
1. **透明**：Popup 的 `AllowsTransparency=true` 下，Border 没设 Background 就整块透明，
   底下的卡片透上来。修：shell.Background = BgBrush + DropShadowEffect 分层。
2. **引导线指错**：上一版把预览（320×190）和引导线放在**并排的两个容器**里，
   `Leader(300, 44, ...)` 的起点被当成第二个容器的坐标 → 线画在了预览内部，文字压在卡片上。
   修：预览与引导线放在**同一个 Canvas**（预览在 0,0），起点直接用预览内元素坐标——
   标题右缘 110/43、正文第一行右缘 200/80、按钮右缘 116/145，折点后文字统一从 x=352 起。

**同时修掉两个交互问题**（第 3 遍代码审查发现）：
- 点卡片打开详情时先 `HideDesignHover()`，否则 Popup 浮在模态窗下面；
- 鼠标移进浮层本身时停掉关闭计时（原来 180ms 后无条件关，想看细节会闪退）。

**验证方式（这次的改进）**：Popup 在离屏环境不会真正弹出，但它的 `Child` 是普通 Border——
UiSmoke 里直接取 `_designPopup.Child` 做 Measure/Arrange 再渲染，**能截图看到引导线与文字**。
新增 3 条断言：背景必须是不透明纯色、引导线恰好 3 条、标注文字含"标题/正文/按钮"。
→ UiSmoke **95 项**，另出 `design-hover.png` 截图。

**版本 1.3.9 → 1.3.10**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 设计参考第三轮：令牌渲染 + 悬浮标注 1.3.9（2026-10-28）

**数据扩展**（`build/extract_design_index.py`）：
- `url`：官网映射表（83 条人工核对，DESIGN.md 正文里没有官网链接、slug 不总等于域名）；
- `typography`：从 YAML 的 `typography:` 块取 heading（display-* 优先）与 body 两级的
  fontFamily / fontSize / fontWeight / lineHeight / letterSpacing（73/83 有）；
- `radius`：`rounded:` 块的 md（按钮）/ lg（卡片）（73/83 有）。
- **坑**：heredoc 把正则里的 `\s` 写成了 `/s`，导致 typography 全部提取为空——
  症状是"字段有但值是空的"，靠直接调 extract_typography 才发现。

**缩略图按令牌重渲染**（`BuildPreviewCore`，基准画布 320×190）：
标题用真实品牌名 + heading 的字号（×0.34 缩放）/字重、正文两行按 body 字号、
按钮按 radius.md 圆角 + 主色填充、卡片块按 radius.lg。卡片里用 Viewbox 缩到 88 高，
所以"Claude 的衬线标题 + 陶土胶囊按钮"和"Cursor 的橙色圆角按钮"能看出区别。
**WPF 的 TextBlock 没有 LetterSpacing**（那是 UWP），字距只进标注文字。

**字体**：不打包字体文件（商业字体不能分发；可变字体在 WPF 里兼容性差），
改为按字形特征回退——serif 类（Copernicus/Tiempos/Editorial）→ Georgia、
mono 类 → Consolas、其余 → Segoe UI；**卡片始终标注真实字体名**。

**悬浮放大层**（`ShowDesignHover`）：
悬浮 380ms 后从卡片右侧弹出（Popup，超屏自动翻边），左边 1:1 预览、
右边三条虚线引导线（标题/正文/按钮）+ 规范标注（字体 字号/行高 · 字重、
正文 字号/行高 · 颜色、按钮 radius · 颜色）。
**入场动效**：ScaleTransform 0.92→1 + Opacity 0→1，180ms CubicEase（从左侧"长出来"）。
引导线坐标直接写死——因为预览是自己画的、坐标已知，不用测量真实控件。

**官网链接**：只在详情浮层里显示（`官网 claude.ai ↗`，点击开默认浏览器）。

**测试**：UiSmoke +2 条"按令牌渲染"断言（缩略图标题字号落在 heading×0.34 区间、
按钮圆角落在 radius.md 区间）→ **92 项**。

**版本 1.3.8 → 1.3.9**（self-contained 50.4MB），已上传 NAS。
验收：run_all 24/24、UiSmoke 92、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke、test_design_library 全过；Release 0 警告 0 错误。

## 悬浮层细节 1.3.12（2026-10-28，用户截图）

1. **删掉卡片的 ToolTip**：悬停时 ToolTip 和悬浮放大层同时弹出，ToolTip 正好压在预览中央
   （用户截图里那块黄色大提示）——卡片不再设 ToolTip，说明文字本来就在悬浮层顶部。
2. **色板改长条色块**：原来一行三个 hex 太挤，改为「色板」+ 132×14 的长条，
   内部三列均分展示主/辅/底色（加 1px 半透明白边，浅色段在深底上也有边界）。
   `Leader` 拆成 `Leader`（文字）与 `LeaderContent`（任意元素），色板走后者。

**版本 1.3.11 → 1.3.12**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 悬浮层细节 1.3.12（2026-10-28，用户截图）

1. **删掉卡片的 ToolTip**：悬停时 ToolTip 和悬浮放大层同时弹出，ToolTip 正好压在预览中央
   （用户截图里那块黄色大提示）——卡片不再设 ToolTip，说明文字本来就在悬浮层顶部。
2. **色板改长条色块**：原来一行三个 hex 太挤，改为「色板」+ 132×14 的长条，
   内部三列均分展示主/辅/底色（加 1px 半透明白边，浅色段在深底上也有边界）。
   `Leader` 拆成 `Leader`（文字）与 `LeaderContent`（任意元素），色板走后者。

**版本 1.3.11 → 1.3.12**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 悬浮层补充标注 + 收窄 + 新动效 1.3.11（2026-10-28）

1. **标注从 3 条加到 5 条**：标题 / **容器（radius.lg + 背景色）** / 正文 / 按钮 /
   **色板（主·辅·底三色汇总）**。容器与色板指向预览右上/右下角（早先指向左上角会让
   长虚线横穿整个预览）。
2. **窗口收窄**：画布 640 → **560**（预览 320 + 标注区 240），右侧不再留大片空白；
   标注文字宽按 `canvasW - textX - 8` 计算，不会裁切。
3. **动效改成"从缩略图处放大，右侧延伸出标注"**：
   - shell 整体淡入 120ms + 0.96→1（160ms）
   - **预览先 scale 0.9→1 弹入（200ms）**
   - 5 条标注**按 70ms 间隔依次淡入**（140/210/280/350/420ms 起）
   - 用"逐条淡入"而不是"宽度裁剪"：线要跨到预览内部坐标，裁剪方案会把起点裁掉。
4. **测试**：动画在离屏环境不推进（标注停在 Opacity=0），截图前手动把标注组置为可见
   （只影响测试渲染）。断言更新为"五条引导线 + 五类标注齐全"→ UiSmoke **95 项**。

**版本 1.3.10 → 1.3.11**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 悬浮层修复 1.3.10（2026-10-28，用户截图：透明 + 指向错误）

**两个根因**（都出在"两个容器并排"的布局上）：
1. **透明**：Popup 的 `AllowsTransparency=true` 下，Border 没设 Background 就整块透明，
   底下的卡片透上来。修：shell.Background = BgBrush + DropShadowEffect 分层。
2. **引导线指错**：上一版把预览（320×190）和引导线放在**并排的两个容器**里，
   `Leader(300, 44, ...)` 的起点被当成第二个容器的坐标 → 线画在了预览内部，文字压在卡片上。
   修：预览与引导线放在**同一个 Canvas**（预览在 0,0），起点直接用预览内元素坐标——
   标题右缘 110/43、正文第一行右缘 200/80、按钮右缘 116/145，折点后文字统一从 x=352 起。

**同时修掉两个交互问题**（第 3 遍代码审查发现）：
- 点卡片打开详情时先 `HideDesignHover()`，否则 Popup 浮在模态窗下面；
- 鼠标移进浮层本身时停掉关闭计时（原来 180ms 后无条件关，想看细节会闪退）。

**验证方式（这次的改进）**：Popup 在离屏环境不会真正弹出，但它的 `Child` 是普通 Border——
UiSmoke 里直接取 `_designPopup.Child` 做 Measure/Arrange 再渲染，**能截图看到引导线与文字**。
新增 3 条断言：背景必须是不透明纯色、引导线恰好 3 条、标注文字含"标题/正文/按钮"。
→ UiSmoke **95 项**，另出 `design-hover.png` 截图。

**版本 1.3.9 → 1.3.10**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 95、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release 0 警告 0 错误。

## 设计参考第三轮：令牌渲染 + 悬浮标注 1.3.9（2026-10-28）

**数据扩展**（`build/extract_design_index.py`）：
- `url`：官网映射表（83 条人工核对，DESIGN.md 正文里没有官网链接、slug 不总等于域名）；
- `typography`：从 YAML 的 `typography:` 块取 heading（display-* 优先）与 body 两级的
  fontFamily / fontSize / fontWeight / lineHeight / letterSpacing（73/83 有）；
- `radius`：`rounded:` 块的 md（按钮）/ lg（卡片）（73/83 有）。
- **坑**：heredoc 把正则里的 `\s` 写成了 `/s`，导致 typography 全部提取为空——
  症状是"字段有但值是空的"，靠直接调 extract_typography 才发现。

**缩略图按令牌重渲染**（`BuildPreviewCore`，基准画布 320×190）：
标题用真实品牌名 + heading 的字号（×0.34 缩放）/字重、正文两行按 body 字号、
按钮按 radius.md 圆角 + 主色填充、卡片块按 radius.lg。卡片里用 Viewbox 缩到 88 高，
所以"Claude 的衬线标题 + 陶土胶囊按钮"和"Cursor 的橙色圆角按钮"能看出区别。
**WPF 的 TextBlock 没有 LetterSpacing**（那是 UWP），字距只进标注文字。

**字体**：不打包字体文件（商业字体不能分发；可变字体在 WPF 里兼容性差），
改为按字形特征回退——serif 类（Copernicus/Tiempos/Editorial）→ Georgia、
mono 类 → Consolas、其余 → Segoe UI；**卡片始终标注真实字体名**。

**悬浮放大层**（`ShowDesignHover`）：
悬浮 380ms 后从卡片右侧弹出（Popup，超屏自动翻边），左边 1:1 预览、
右边三条虚线引导线（标题/正文/按钮）+ 规范标注（字体 字号/行高 · 字重、
正文 字号/行高 · 颜色、按钮 radius · 颜色）。
**入场动效**：ScaleTransform 0.92→1 + Opacity 0→1，180ms CubicEase（从左侧"长出来"）。
引导线坐标直接写死——因为预览是自己画的、坐标已知，不用测量真实控件。

**官网链接**：只在详情浮层里显示（`官网 claude.ai ↗`，点击开默认浏览器）。

**测试**：UiSmoke +2 条"按令牌渲染"断言（缩略图标题字号落在 heading×0.34 区间、
按钮圆角落在 radius.md 区间）→ **92 项**。

**版本 1.3.8 → 1.3.9**（self-contained 50.4MB），已上传 NAS。
验收：run_all 24/24、UiSmoke 92、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke、test_design_library 全过；Release 0 警告 0 错误。

## 设计参考第二轮打磨 1.3.8（2026-10-28，用户第二次截图反馈）

1. **浮层关闭按钮仍"看不出来"**：ModalShell 的关闭按钮套了 `Btn` 样式，最小宽/Padding 把 ✕
   压成半个符号。修：不套样式，30×26 透明按钮 + 13px ✕ + 明确 ToolTip。
2. **搜索框看不出是搜索、没对齐**：裸 TextBox 在深色面板上只剩一个几乎不可见的暗框。
   修：外层 Border 负责外观（#24242C 底 + #424250 边 + 圆角），内层透明 TextBox +
   ⌕ 图标 + "搜索品牌或风格…"占位文字（有输入即隐藏）。位置放在分类 chip 行的末尾
   （WrapPanel 内），与 chip 同排——比单独占行更省空间，也不会被标题挤成 0 宽。
3. **卡片不自适应（拉宽留空当）**：从"固定 188 宽 + 事后改宽度"改为
   **每个分类一个 Grid + N 个 Star 列**，卡片在列内 Stretch 自动铺满；
   列数按可用宽度算（`TargetColumns`，未布局时给 6）。拉宽/缩窄时列数变化才重建。
4. **几个坑（都记下来）**：
   - **测试文件重复声明变量导致编译失败，`tail -1` 把错误吃掉了**——跑了三四轮"旧二进制"，
     把布局问题误判成 WPF 怪异行为，白耗半小时。第二次踩同一个坑（第一次是进程锁 exe）。
     → **构建输出必须整段看，不能只看最后一行**。
   - `System.Windows.Shapes.Path` 与 `System.IO.Path` 命名冲突：`using` 去掉，`new` 全名。
   - 面板改为**每次 Show 重建**（先移除旧实例）：缓存字段指向的实例可能不在视觉树里。
   - 离屏渲染测不出动态构建子树的 `ActualWidth`（手动 Measure/Arrange 不重排新加入的节点）——
     搜索框断言收敛为结构断言（存在 + 宽度配置 + 占位文字），像素效果以真机为准。

**版本 1.3.7 → 1.3.8**（self-contained 50.4MB），已上传 NAS。
验收：run_all 24/24、UiSmoke **90**、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release `-warnaserror` 0 警告 0 错误。

## 设计参考入口归位 1.3.7（2026-10-28，用户截图纠正）

**问题**：1.3.6 把「设计参考」按钮加在 `BtnBrowse`（"选择工程"）后面——那是**工程内工具栏**，
于是它出现在打开工程后的标题栏上（用户截图红箭头）。用户要的是工程库首页。

**根因**：grep 到 `BtnBrowse` 就当成首页按钮，没确认它属于哪一层 XAML。
工程库首页的按钮是 `BtnAddProject`（"+ 添加工程"，在 LibraryRoot 标题区右对齐）。

**修**：删掉工程内工具栏那个；加进 LibraryRoot 标题区，与「+ 添加工程」并排。

**防回归**：UiSmoke 新增断言"入口按钮在工程库页面内（不在工程工具栏）"——从按钮沿
VisualTree 向上找祖先里有没有 LibraryRoot，找得到才算过。89 项全过；
补 `library-home` 截图（工程库原始状态，能看到两个按钮的位置）。

**版本 1.3.6 → 1.3.7**；安装包已上传 NAS。
验收：run_all 24/24、UiSmoke 89、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release `-warnaserror` 0 警告。

## 设计参考面板返工 1.3.6（2026-10-28，用户四条真机反馈）

1. **详情浮层"关闭"按钮看不到**：三个按钮文案太长（"复制提示词（不带 MCP）"等）在 620 宽
   弹窗里挤爆。修：文案缩成"复制（不带 MCP）/ 复制（带 MCP）/ 关闭"，面板加宽到 660，
   并补了"关闭"按钮的窗口引用晚绑（上一版回调是空的，窗口根本关不掉）。
2. **位置错了——盖住整个工作区**：v1 把面板挂在主 Grid（Row0/RowSpan3），会盖掉标题与菜单，
   用户原话"你把设计参考放到了主工作视图里！还很大！"。改成**嵌进工程库页面的内容区**
   （`LibraryRoot` Row 1 的同一格，与 `LibraryContent` 互斥显隐），标题区还在、
   面板大小 = 工程库内容区。
3. **横向滚动/卡片不自适应**：显式 `HorizontalScrollBarVisibility=Disabled`，
   卡片固定 188 宽 + WrapPanel 自动换列（1200px 下 6 列），只允许竖向滚动。
4. **看不清是啥 + 筛选全英文**：
   - 分类全部中文化（AI 与模型 / 开发者工具 / 后端与运维 / 生产力工具 / 设计工具 /
     金融与加密 / 电商与零售 / 媒体与消费 / 汽车 / 怀旧网页），chip 与分组标题都用中文；
   - 卡片改为**用色板画迷你界面**（顶部三个小圆点 + 主色标题条 + 两行辅色正文 +
     主色圆角按钮，底色取第三个色并按亮度决定前景），一眼能看出这个设计的深浅与气质；
   - 主题色从方块色带改成一排**小圆点**（8px，带 hex ToolTip）。

**测试同步**：UiSmoke 新增"与工程列表同格互斥"断言、分组标题改中文、卡片宽 188；
截图对象改为 LibraryRoot（能看到标题区与内容区的嵌合）。88 项全过。

**版本 1.3.5 → 1.3.6**（self-contained 50.4MB），已上传 NAS。
验收：run_all 24/24、UiSmoke 88、HostSmoke、ViewportSmoke、smoke_windows、
e2e_injection、WebSmoke 全过；Release `-warnaserror` 0 警告。

## 设计系统库接入 1.3.5（2026-10-28）

**来源**：`VoltAgent/awesome-design-md`（MIT），固定 commit `3b60532`（2026-10-14），
84 个品牌 × 每份约 560 行 DESIGN.md（9 章：主题氛围/色板/字体/组件/布局/层次/
Do's & Don'ts/响应式/Agent 提示指南）。3.8MB Markdown，压缩后约 0.6MB。

**收录与索引**（`agent/design-md/`，随包分发）：
- 只收 DESIGN.md + LICENSE + 上游 README 快照（`SOURCE-README.md`）；
  **1win（博彩站）连目录一起剔除**，不做"文件还在只是没列"；
- `build/extract_design_index.py` 生成 `index.json`：分类来自 README 的 `###`（10 类），
  tagline 用 README 人工描述，色板取 DESIGN.md 前 3 个 hex，字体取 fontFamily，
  Do's 取前 3 条。硬规矩：解析 0 条就退出、不产出空索引；README/目录双向不匹配全部打印
  （slack 上游漏列 → 人工归入生产力）。
- 字体名带引号的坑：`fontFamily: 'CopernicusText'` 单引号要剥，否则卡片显示 `'CopernicusText'`。

**MCP 两个工具**（`mcp_server.py`，工具数 12 → **14**）：
- `list_design_systems(category?, search?)`：紧凑文本分组列出（slug/名称/tagline/色值），
  不返回 JSON——控制上下文；
- `get_design_system(name)`：返回完整 DESIGN.md（10-40KB）+ 来源头。
- 读文件用 `Path(__file__).parent/design-md`——发布时 agent 目录整体拷贝，零额外打包逻辑。

**UI（首页入口 + 整屏面板）**：
- 首页"选择工程"旁加「设计参考」按钮；视图菜单加「设计参考…」兜底
  （**不放工程内侧边条**：首页是全屏覆盖，侧边条在那里不可见；且挑风格属于"开工前的准备"）；
- 面板：分类 chip（单选+全部）+ 搜索框（品牌/风格/分类）+ 分组标题 + 卡片栅格；
  卡片用**向量色带**（三条主色）+ 名称 + tagline + 分类/字体，不截图；
- 详情浮层：色板 hex / 字体 / 三条 Do's + 两个复制按钮——
  「带 MCP」提示词让 AI 自己调 get_design_system；「不带 MCP」把 tokens 内联进去，
  **没接 MCP 的 AI 也能开箱用**。

**打包 bug（自查发现）**：`build_installer.ps1` 的 `Copy-Item -Recurse` 在目标已存在时
会把源**嵌套**复制成 `agent\agent`，导致 design-md/mcp_server.py 根本没进发布目录——
第一次打包出来的安装包里没有设计库。修：先 Remove-Item 再 Copy；并验证发布目录里
`agent/design-md/index.json` 存在、83 个品牌目录、无 1win。

**测试**：新增 `tests/test_design_library.py`（19 条：索引↔文件双向一致、剔除生效、
token 覆盖率、两个 handler 行为）；UiSmoke +4（面板显示/83 卡片/分组标题/搜索过滤）。
run_all 23 → **24**，UiSmoke 81 → **87**。

**版本 1.3.4 → 1.3.5**（self-contained 50.4MB），安装包已上传 NAS。

**验收**：run_all 24/24、HostSmoke、WebSmoke 209、UiSmoke 87、ViewportSmoke、
smoke_windows、e2e_injection 全过；Release `-warnaserror` 0 警告 0 错误。

## 首页类型徽章改实色底 1.3.4（2026-10-27，用户反馈"背景不同看不出来"）

**问题**：卡片左上角的类型徽章原来是**同一个半透明深底**（#CC1B1B1F），只有 10px
文字颜色不同（玫红 vs 绿）——压在缩略图上，色差全被底吃掉了，"看不出区别"。

**改法（GitHub 语言色标的做法）**：实色底 + 白色 SemiBold 文字——
- PyQt：深玫红 `#C9244D`（品牌 accent 加深，白字对比 ≈5.4:1）
- HTML：深绿 `#1F7A5A`（白字对比 ≈5.1:1）
- 圆角 3→4、内边距 6,1→7,2；`KindLabel` 同步从"网页"改成"HTML"（用户的叫法）

**验证方式**：UiSmoke 新增首页卡片场景——用真实 DataTemplate 渲染 PyQt/HTML 两张
卡片，**断言徽章底色**（`#FFC9244D` / `#FF1F7A5A`）+ 出一张截图（card-badges.png）。
截图确认两色在缩略图上区分明显。UiSmoke 81 → **83**。

**版本 1.3.3 → 1.3.4**（self-contained 50 MB），安装包已上传 NAS。

## 更新弹窗重做 1.3.3（2026-10-27，用户骂出来的）

**上一版三个硬伤**（用户原话："那是什么玩意啊"）：
1. **主按钮没套样式**——裸 WPF 默认 Button，深色弹窗里白底浅字，"看不清楚的下载按钮"；
2. **下载一路走到底**——主按钮叫"下载并安装"，用户以为点一下就开始装（下载完直接
   变"立即安装"，中间没有"已就绪"的停顿）；
3. 按钮分散在正文和底部两处，不像正经对话框。

**按主流做法（VS Code / Chrome / 飞书）重写三阶段**：
- ① 发现新版：`QScope 1.3.3 可用` + 当前版本 + [稍后提醒] [下载更新]（AccentBtn）
- ② 下载中：进度条 + 已下载/总量 + 速度，主按钮变 [取消下载]——**任何情况不会自己进安装**
- ③ 已就绪：`下载完成。重启 QScope 后自动安装…` + [稍后] [立即重启安装]
- 按钮统一右下角一行、全站同款样式（AccentBtn / Btn 资源）；关窗 = 稍后（取消在途下载）

**安装前守门（兑现文案的承诺）**：`UpdateDialog.Show(..., installGuard)`——
网页模式还有未保存改动时，"立即重启安装"会被拦下并弹出说明（改动条数 + 请先保存）。
`WebModeController.PendingChangeCount` 提供计数。上一版文案写了"不会丢改动"但代码没有
任何保护——**文案不能承诺代码做不到的事**。

**版本 1.3.2 → 1.3.3**（self-contained 50 MB），安装包已上传 NAS。

**验收**：run_all 23/23、HostSmoke、WebSmoke 209、UiSmoke 81、ViewportSmoke、
smoke_windows、e2e_injection 全过；Debug 0 警告 0 错误。

## 视口按钮真根因 + 树列可拖 1.3.2（2026-10-27，用户二次真机反馈）

**"按钮点了没反应、下拉就没问题"——这次是真根因**：
`BuildViewportButtons` 里 `for (int i…)` 的循环变量是**所有迭代共享的同一个变量**，
`btn.Click += (_,_) => SelectViewport(i)` 让每个按钮都捕获同一个 i——循环结束后
i = 7，**每个按钮点击都调 SelectViewport(7)** → 越界 → `ApplyViewport` 直接 return，
页面毫无变化、连选中高亮都没有。下拉菜单走的是 SelectionChanged（参数独立），
所以从来没问题。
修复：循环内 `int idx = i;` 复制后捕获。UiSmoke +4 条**真实点击**断言（RaiseEvent
走同一条 Click 管线）：点第 2 个 → 第 2 个选中其余取消；点第 4 个同样正确——
专门钉这个闭包陷阱。

**教训**：C# 的 `for` 循环变量只有一个实例（`foreach` 每次迭代新建）。「UI 测了
按钮生成了、没测点击之后的索引」正是漏点——只断言"按钮存在"的测试抓不到这类 bug。

**树列加宽 + 可拖动**：`TreeColDef` 260 → **320**（MinWidth 220 / MaxWidth 700）；
树面板右边缘加竖向 GridSplitter（放在树列内 + `ResizeBehavior=CurrentAndNext` 调整
树列与属性列）——不加新列，避免全表 Grid.Column 索引整体右移；展开多层时可手动拉宽。

**版本 1.3.1 → 1.3.2**（self-contained 50 MB）；安装包已上传 NAS。

**验收**：UiSmoke **81**（4 条视口点击断言）、ViewportSmoke PASS、WebSmoke 209、
run_all 23/23、HostSmoke / smoke_windows / e2e_injection 全过。

## 视口按钮修复 + self-contained 打包 1.3.1（2026-10-27，用户真机反馈）

**视口按钮"不起作用"的根因**（真机反馈驱动，UiSmoke 深度场景定位）：
MainWindow 的 `ZoomFactor = 1.0` 与 ViewportSmoke 验证过的 `ZoomFactor = scale`
**组合矛盾**——正确的组合是 `width = 预设 × scale` **且** `ZoomFactor = scale`
（布局视口 = 预设×scale ÷ scale = 预设）。错误组合下布局变成"预设×scale"（375 在
窄预览区变 350、横版预设全坏）。两个文件的注释曾经各说各话，已统一成实测结论。
修复用 ViewportSmoke 的 CDP 实测覆盖回归（PASS）。

**UiSmoke 深度场景的边界（实测认知）**：为定位这个问题给 UiSmoke 加了"真实
WebView2 + 程序化点击"场景，撞上 WebView2 的硬限制——`EnsureCoreWebView2Async`
**要求 Application 的事件循环已经在跑**（Application.Run），UiSmoke 的 PushFrame
泵也不够（实测报 "cannot be used before the application's event loop has
started running"）。场景收敛为可测部分（按钮组生成 + 选中态切换，79 项），
真实链路以 ViewportSmoke + 代码审查覆盖。

**删了暗色切换与视口截图按钮**（用户真机反馈没什么用）——连同 handler 与 README 说明。

**self-contained 打包**：用户问"怎么只有 4M"——之前是依赖框架版（目标机要自己装
.NET 8 Desktop Runtime）。改为 `-r win-x64 --self-contained true`：**50 MB**，
自带运行时装完即用，符合 dudu"打包 = 完整的安装包"的规范。

**版本 1.3.0 → 1.3.1**；安装包已上传 NAS（更新目录现有 1.2.0/1.3.0/1.3.1，
FindLatest 取最大，历史版本可回退）。

**验收**：ViewportSmoke PASS、WebSmoke 209、UiSmoke 79、run_all 23/23、
HostSmoke / smoke_windows / e2e_injection 全过。

## 自动更新链路 + 中文安装包 1.3.0（2026-10-27，已推送并上传 NAS）

**OPT-058 软件自动更新**（dudu 家族更新链路的 C# 版）：
- `Services/Updater.cs`：目录页（`.index.php` 与裸路径双试）正则取版本 →
  `System.Version` 数字比较（1.10.0 > 1.9.0）→ 当前版本单一来源 = csproj（与关于页同源）；
  下载到 `%TEMP%\QScopeUpdate\`（1MB/0.2s 限频进度 + 100KB 下限防半截包）→
  静默安装 `/SILENT /CLOSEAPPLICATIONS`，装完由 iss [Run] 段拉起新版。
  **自签证书放行**写在类注释里（私有 NAS 源，只传公开安装包，风险面成立）。
- `Views/UpdateDialog.cs`：主按钮一个、文案与行为随状态走（下载并安装 → 立即安装 /
  重试）；下载完成**不**自动重启——安装会关掉当前进程，用户该有一瞬知情。
- 入口：帮助菜单「检查更新」（手动，结果必给反馈）+ 启动 3 秒静默检查
  （AppSettings.AutoCheckUpdates，默认开；失败只写日志——刚开机网络未必就绪）。
- WebSmoke +3：目录页解析（1.2.0+1.3.0 并存取 1.3.0 / 数字比较 / 空目录 null）。

**中文安装包**：简中 ISL 终于拉到——main 分支已移除 `ChineseSimplified.isl`（404 根因），
从 **issrc is-6_4_3 tag** 拿到正版翻译（20.6KB）。iss 切回简中，向导全中文。
版本 1.2.0 → **1.3.0**（新增自动更新）。

**上传 NAS**：nasmanager 上传 1.3.0 安装包到 `/volume1/web/download/QScope/`，
curl 实测更新目录同时有 1.2.0 与 1.3.0，下载 URL 200——**更新闭环成立**：
装着 1.2.0 的用户启动后会自动发现 1.3.0 并可一键升级。

**覆盖边界**（如实）：检查/解析有单测；下载与安装器启动为 IO 代码（结构简单、
参数与 dudu 模板一致），以代码审查验证；"1.2.0 装机 → 弹窗 → 升级到 1.3.0"的真机
端到端需要人工点弹窗，留给首次使用验证。

**验收**：WebSmoke **209**、run_all 23/23、HostSmoke / UiSmoke 77 / smoke_windows /
e2e_injection 全过；Release `-warnaserror` 0 警告 0 错误。

## 预览浏览器增强（2026-10-27，用户点名 + 新增三项）

**OPT-054 视口预设按钮组**：两级下拉（点开→选）改为一排互斥 ToggleButton
（自适应 / 375 / 390 / 768 / 1024 / 1280 / 1920），一击直达；长名放 ToolTip；
按钮由代码按 `Viewports` 列表生成（加预设只改一处），复用 TogglePick 样式；
选中态跨模式切换保留。ApplyViewport 的 CDP 逻辑一字未动，只换了 UI 入口。

**OPT-055 页面错误转发**：probe 捕获 `console.error` / 未捕获异常 / 被拒绝的
Promise → postMessage → 宿主日志（`[page] [console.error] …`）。
只转 error 级（log/warn 太吵），500ms 同文本去重。审查别人的界面时，
页面自己的报错是最重要的线索——以前它只存在于 F12 里。
WebSmoke +2 端到端（error-test.html 夹具：console.error 与 undefinedFn 都被收到）。

**OPT-056 暗色一键切换**：工具条 🌙 按钮 → `Profile.PreferredColorScheme`
（prefers-color-scheme）。只对支持暗色适配的页面生效，不支持就纹丝不动——说清楚就行。

**OPT-057 视口截图**：📷 按钮 → `CapturePreviewAsync` 存 PNG 到 `%TEMP%\QScope\`
（文件名带毫秒防覆盖），路径写日志——审查界面的"存证"按钮。

**覆盖边界**：视口按钮组 / 暗色切换 / 视口截图是宿主 UI，现有测试框架无法自动化
（WebSmoke 裸探针层、UiSmoke 假树面板）——以代码审查 + 编译验证；页面错误转发
走探针层，WebSmoke 端到端覆盖。

**验收**：WebSmoke **206**、run_all 23/23、HostSmoke / UiSmoke 77 / smoke_windows /
e2e_injection 全过；Release `-warnaserror` 0 警告 0 错误。

## 三件增量优化第二批（2026-10-27，均已推送）

**OPT-052 dev server 映射会话**：按网址打开的弹窗加可选「本地源码目录」——填了升级为
**映射会话**：`CanRecordSourceChanges` 放行、`_currentPage` 由 URL 路径映射为相对源文件
（`PagePathMapper`：/ → index.html、%xx 解码、SPA 路由**原样返回不猜文件名**——
Build 查不到文件明确 Skipped）、SaveAll 的 root 用映射目录。三道边界：
映射目录必须真实存在（无效输入拒绝并说明）、`ResolveFull` 防目录穿越（前缀比较补
分隔符——否则 `site` 放行 `site2`）、`_mappedDir` 在 Detach/切回目录工程时清空。
覆盖：WebSmoke +10（映射 6 条纯逻辑、集成链路 controller 无自动化与既往同模式）。

**OPT-053 Tailwind / 工具类工程提示**：`PatchResult.Warnings` + `LooksLikeUtilityClasses`
（启发式**宁漏勿误**：任意值语法 `bg-[#123]` 命中 1 个即疑似；间距/尺寸前缀+数字命中 ≥2
才算，单个 `p-4` 可能是普通 class 名）。差异预览弹窗显示黄色提示（不影响落盘）。
WebSmoke +4（3 条纯逻辑 + 1 条端到端）。

**find_nodes 缓存：核实后不做**——列清单时说"每次全树扫描有开销"是没细看实现的推测：
`FindUiNodes` 是 `_rootList`（内存树）上的纯递归，2000 节点微秒级，且只在 MCP 客户端
显式调用时执行、不在轮询路径上。加缓存反而引入树刷新时的失效复杂度。

**自查发现并修复**：`ResolveFull` 前缀比较没补目录分隔符，`C://tmp//site` 会放行
`C://tmp//site2//…` 的逃逸——同前缀兄弟目录的断言（site ≠ site2）当场抓到。

**验收**：WebSmoke **204**、run_all 23/23、HostSmoke / UiSmoke 77 / smoke_windows /
e2e_injection 全过；Debug / Release `-warnaserror` 0 警告 0 错误。

## 收尾后的三项增量优化（2026-10-27 下午，均已推送）

来源是收尾时列出的"还有优化空间"清单，按价值排序做了前三件：

**#1 悬浮态改动的会话一致性**（`16d5a09`）
:hover 的实时效果住在探针内存里，页面导航后就没了；宿主改动记录还在——
"页面上看不见、保存时却写进源码"的不一致。修法是**重放**而非清空记录：
`OnPageReady → PullTree → ReplayHoverChangesAsync`，把 `_changes` 里的 hover: 改动
经 `_bridge` 直发（不重复记录、不压撤销栈；失败静默跳过，记录保留仍可保存）。
覆盖边界如实标注：宿主重放链路在三套测试里都无法自动化（WebSmoke 裸探针层 /
UiSmoke 假树面板 / HostSmoke 是 PyQt 工程），以代码审查 + 编译验证；
WebSmoke +3 覆盖它的**前提**（探针就绪 / hover 落账 / 导航后记账确已清空）。
教训：第一版断言用了 attrs.html 的 `input#nameBox`，页面却在 index.html——
写跨页面断言前先确认元素在哪一页。

**#3 树节点类别图标**（`a16e967`）
`ElementProfile.CategoryGlyph`：11 类各一个常见字符（A 文本 / ↗ 外链 / ♪ 媒体 /
▷ 按钮 / ▭ 输入框 / ≡ 列表表格 / □ 容器 / ◆ 根 / % 进度 / ▪ 数据项 / · 未知）。
选字原则：微软雅黑必有、形状或含义直白——生僻符号在部分系统字体下是豆腐块。
网页树从固定 ◆ 换成 `CategoryGlyph`（现算不落快照，与 CategoryLabel 同策略）；
PyQt 树保持 KindGlyph（角色）+ CategoryLabel 不变。WebSmoke +1。

**#6 run_all 并行 4 路**（`387d46b`）
23 个 test_*.py 是相互独立的进程，瓶颈是每个进程冷启动 import PyQt6 的 1~2 秒
（I/O 等待型）——线程池并发子进程正好吃掉它：**35s → 10.9s**。输出按固定顺序
聚合，判定逻辑（退出码 + FAIL 词兜底）一字未动；计时敏感的 e2e / smoke_windows
本就不在这个集合里。实测三次 23/23。

**验证**：WebSmoke 194 / run_all 23/23 / HostSmoke / UiSmoke 77 / smoke_windows /
e2e_injection 全过；Debug 0 警告 0 错误。

## 收尾代码复查（2026-10-27，推送前全面检查发现并修复）

对当日全部 diff 做代码级复查（区别于回归测试：读代码找逻辑与边界问题），发现两个真问题：

**1. 悬浮态对跨文档元素生成非法 CSS（probe.js）**
`applyHoverStyle` 把 hoverMap 的键直接当选择器写进 `<style>`——shadow/iframe 内元素的
路径含 ` >>> `，不是合法 CSS，浏览器**静默丢弃**：面板显示"改成功"，页面实际没效果。
修复：`set` 对跨文档路径明确返回错误（:hover 规则必须注入元素所在文档才能生效）；
`applyHoverStyle` 防御性跳过这类键。`WebSmoke` +1（跨文档 set hover 必须回 ok:false）。

**2. `_qss_color` 读回旧值 / 读到状态色（serializer.py）**
原实现 `re.search` 取**第一个**匹配，两个污染源：
- override 块拼在用户 QSS **之后**，用户已有 `color:` 时读到的是旧值；
- `{selector}:hover { color: … }` 悬浮块里的 color 会被读成常态文字色。
修复：按块解析——只认"无选择器的顶层声明串"和"选择器含 `#objectName`（或类型名）
且不含 :hover 的块"（即 `_apply_overrides` 生成的形态），同一位置取最后一个；
用户别的块、:hover 块、滚动条子控件块一律不认，取不到回落调色板。
`test_serializer_coverage` +5（旧块不认 / hover 块跳过 / 顶层串 / 非本控件块 / fg-bg 分离）。

**未复现的偶发（留痕）**：`WebSmoke` 在"同一条命令里背靠背跑两遍"时偶发 1 项失败，
单跑与连跑三次均稳定 190/190，无法复现，判定为 WebView2 环境残留争用（测试基建），
不为此引入复杂修复；跑它时保持单实例即可。

## OPT-016 Shadow DOM / iframe 进树（已完成 2026-10-27）

**为什么当初排到后面**：路径模型（`body > tag:nth-of-type`）是树过滤、补丁、撤销、预览四条线
共用的骨架，动它要全线跟进。做完后的结论：真正要改的只有三处，因为**把边界建模成路径标记**
而不是"第二种节点"。

**设计**：cssPath 遇到跨文档边界（shadowRoot / 同源 iframe 文档）就产出
`host路径 >>> 子文档内相对段`；`resolve` 按同样的分界逐段降入 `shadowRoot`（优先）或
`contentDocument`。于是 **set / setattr / unset / 撤销 / 定位全部自动支持**——它们都走 resolve。
枚举侧把 shadow children 与 iframe body children 当 host 的孩子。

**三处跟进**：
- 探针：cssPath/resolve/enumNode（约 90 行）；`window.top !== window` 的文档不装探针
  ——否则 iframe 里的探针用自己的短路径上报，会在主文档错误命中同名元素；
- 元素预览：`BuildElementRectScript` 优先走 `__qscope.resolve`（探针未就绪回退主文档）；
- 回写：ElementPath 含 `>>>` 的改动**明确 Skipped**（shadow 内容是脚本渲染的，
  iframe 内容在另一文档——对应哪个文件不是本页能回答的），页面实时效果保留。

**已知边界**（能力边界，不是 bug）：closed shadow（JS 拿不到 root）、跨源 iframe（安全限制）、
iframe 套 iframe 的二级嵌套（findFrameHost 只查主文档）。

**验收**：`demo-web/shadow-test.html` 夹具（Web Component + srcdoc iframe），
`WebSmoke` +7：shadow/iframe 枚举进树、实时改在 shadow 内与 iframe 内分别用 computed 验证、
预览矩形能取到、回写明确跳过。189 项 PASS。

## OPT-044 MainWindow 拆分（已完成 2026-10-27）

**方式**：partial class 拆文件，不是拆独立类——主文件里方法之间通过几十个实例字段互相
调用（`_session` / `_web` / `_current` / `AppendLog`…），拆类要传的依赖比拆出来的收益还多。
partial 是 WPF 大类的标准做法，风险=纯剪切-粘贴。

**结果**：`MainWindow.xaml.cs` 4772 → 2619 行；四个 partial（属性检查器 1275 / MCP 通道 422 /
回写预览+PyQt 撤销 323 / Python 定位 225）。

**守恒证明**：脚本核对 git diff——主文件删除的 2153 行，**全部**在 partial 文件中逐行找到
（0 缺失）；没有一行被改写。加上"Debug/Release `-warnaserror` 0 警告"与全套回归不变，
"行为不变"有证据而不是口头承诺。

**没做的**：没有进一步拆（主文件 2619 行还包含工程库/启动停止/树渲染/日志）。
四个文件名即边界，后来者要继续拆有现成样板；再拆的边际收益递减，等真正需要时再说。

**验收**：run_all 23/23；HostSmoke / UiSmoke / smoke_windows / e2e / WebSmoke(189) 全过；
Release `-warnaserror` 0 警告 0 错误。

## pytest 入口：不做（2026-10-27 判断）

原设想给 23 个脚本式测试加 pytest 入口，换来 `-k` 筛选与 fixture。实测 `pytest tests/`
**在收集期直接 access violation 崩溃**：脚本式测试的断言和临时文件操作都在模块顶层执行，
与 pytest 的收集模型不兼容；要迁就是 23 个文件级的重写（顶层流程包函数、共享临时目录、
断言归属重构）。

**收益/成本不成立**：`run_all.py` 已提供聚合 + 失败汇总 + CI 集成（`.github/workflows/ci.yml`）；
`-k` 筛选的价值在日常迭代里可以靠"跑单个脚本"替代（每个脚本本来就独立可执行）。
两个测试入口并存是负担不是能力。`WebSmoke` / `HostSmoke` / `UiSmoke` 是 C# 侧，
pytest 本来就覆盖不到。

**网页侧类别过滤断言**（顺带）：`WebSmoke` +2——按钮类只留按钮自身（祖先保留作路径）、
类别与隐藏开关叠加时隐藏 div 才可见。此前只有 PyQt 侧（UiTreeFilter）有断言，两边对称的
纯逻辑都该钉住。182 项 PASS。

## OPT-030 网页模式状态样式（:hover）（已完成 2026-10-27）

**难点**：内联 style 表达不了伪类，:hover 必须"运行时注入 `<style>` + 保存时写 CSS 文件"两条路。

**做法**：把悬浮态建模成 `hover:<属性名>` 的属性命名空间（如 `hover:background-color`），
让它复用现有管线而不是另起炉灶：
- 探针 `setProp` / `unsetProp` 拦截 `hover:` 前缀 → 记进 `hoverMap`（按 cssPath 键），
  每次变更整体重写 `<style id="qscope-hover">`；枚举对"被改过的元素"多报一个 `hv` 键供面板回显。
- 面板「悬浮态（:hover）」折叠组两行颜色（悬浮文字 / 悬浮背景），走 AddColorRow 同一条编辑通道。
- 撤销零新增代码：`ResolveUndo` 查不到内联声明 → `UndoPlan` 给 Unset → `unsetProp("hover:…")`
  从记账表删除；会话内改过 → SetBack → setProp 写回旧值。
- 回写：**只认 `#id`**（`tag.class:hover` 会波及共享类名的元素，与普通样式同一安全边界）；
  已有 `#id:hover` 规则 → 合并声明；只有基础规则 → 紧跟其后追加；什么都没有 → 页面第一张样式表末尾；
  没有 id / 置空 → 明确 Skipped（页面实时效果保留）。

**过程中抓到的自己**：第一版忘了把 `hover:` 从内联样式分流里排除，
`WebSmoke` 立刻抓到 `style="hover:color: …"`（edits=1 暴露的）——这就是给回写加结构闸门的意义。

**验收**：`WebSmoke` +7（真实浏览器：set 进样式表 / hv 回显 / unset 清除 / 非白名单拒绝；
纯逻辑：首次追加、二次合并不重复、无 id 跳过）。180 项 PASS。

## OPT-043 静默 catch 的取值边界（已完成 2026-10-27）

宿主共 109 处 `catch`：77 处带原因注释，9 处完全空着，其余是多行实现。
"都加日志"是错的（这类失败常成串出现，会把日志刷成雪花），"都不加"也是错的
（用户报"我改了怎么又变回去"，我们手上没线索）。

**立的规矩**（写进 README「诊断日志约定」）：
- **降级**（失败后用户看到的结果不变）→ 可以静默，但必须写清原因；
- **用户可感知失败**（设置没存上、工程没进库、回写失败、轮询挂了）→ 至少留痕；
  若是用户刚点的按钮，必须当场告诉他。

**落地**：
- 新增 `AppLog.WarnOnce(tag, msg)`：写 `%APPDATA%\QScope\crash.log`，同类只记一次。
- `AppSettings.Save()` 改为返回 `bool` + 内部 WarnOnce；用户点开关的两处
  （git 自动提交、MCP 总开关）在失败时**当场**在界面/弹窗里说明"重启后会回到旧值"。
- `ProjectStore.Save` 失败留痕（工程没进库 = 下次首页找不到它）。
- 剩下 6 处空 `catch` 全部补上原因注释；`grep "catch { }"` 现在一处都搜不到（注释行除外）。

**没做的**：没有为此加自动化断言——`WarnOnce` 写的是用户真实日志文件，
测试往里灌数据不合适；它本身逻辑就三行（Set.Add + Write）。这条属于"说清楚没覆盖"，
而不是"假装覆盖了"。

## OPT-042 探针每次 dump 多做一趟全树遍历（已完成 2026-10-27）

`dump()` 每次调 `_collect_thin()`，内部对每个顶层窗口再跑一次 `findChildren(QWidget)`，
等于每帧树序列化做两遍全树遍历。

**改法**：`build_windows(..., thin_sink=[...])` —— 走 `walk` 时顺手把可见的薄元素
（宽或高 <=3px）收进 sink，`dump` 直接拿它当缓存。
`_collect_thin()` **保留**，但只作兜底：`_pick_thin` 在 `_dirty`（结构刚变、dump 还没跟上，
典型是菜单刚弹出鼠标就移上去）时才调它。删掉它会丢掉这个窄窗口里的能力，
而每次 dump 都调它才是真正的浪费——改完两边都不亏。

**验收**：`e2e_injection` 的 demo 里加了一条 2px 分隔线，用新增的 `PICKAT` 按坐标拾取，
断言命中的正是那条线（薄元素吸附依赖这份缓存，缓存没收全就命不中）。

## OPT-050 屏幕坐标 screenX/Y 把父容器偏移算了两次（已完成 2026-10-27）

**现象**：`node["screenX"]` 用 `w.mapToGlobal(g.topLeft())` 算，而 `g = w.geometry()` 是
**父坐标系**里的位置，`mapToGlobal` 期望的却是"控件内坐标"——同一个偏移被叠加两次。
只要控件不在父容器 (0,0)，报出来的屏幕位置就整体偏出去一个 (x, y)。
面板「屏幕位置」一行一直是错的；按坐标取景的功能（截图 / 拾取）会取偏。

**怎么发现的**：写 `PICKAT` 用例时按 `screenX + w/2` 取分隔线中心，结果"无命中"，
而薄元素缓存明明收进了一条（`thin=1`）——坐标不对，不是缓存不对。

**改法**：`w.mapToGlobal(QPoint(0, 0))`（控件局部原点）。MCP 截图早前已经改走探针
`grab()`，所以那条链路不再依赖这个坐标；这次修的是面板显示与按坐标命中。

## OPT-051 `PICKAT` 按坐标命中（已完成 2026-10-27）

`PICKAT:<x>:<y>` 回一行 `PICKAT: q<hexid> <类名>`。走的是与真实鼠标完全相同的 `pick()`
（包括薄元素的 6px 邻域吸附、overlay 排除），所以它既能给自动化验证"拾取没被改坏"，
也是以后 MCP「点这个位置」的底座。命不中时会带上 `thin=<缓存规模> dirty=<是否迟到>`
——这两个数能一眼区分"坐标不对"和"缓存没收全"，省得靠猜。

## OPT-043 82 处静默 catch 的取值边界（待定，P2）

宿主有 82 处 `catch { }` / `catch { /* ... */ }`。多数是刻意的降级（设置读写、遥测、缩略图），
这是对的。但少数把「用户会遇到的失败」也吞了（MCP 快照导出、轮询整体失败）。
**建议立一条规矩**：凡是会改变用户可感知结果的分支，至少落一行日志（日志已有 500 行上限）。

## OPT-044 MainWindow 拆分（待定，P2）

`MainWindow.xaml.cs` 4349 行，同时装着工程库、树渲染、属性面板工厂、进程控制、
MCP 反向通道（约 200 行）、回写预览窗（约 200 行）、git 状态。
**建议按「能独立测试」切三块**：`McpCommandHost`、`PatchPreviewWindow`、`PythonLocator`。
三块都不碰 UI 状态机，风险可控，且能让 HostSmoke 直接覆盖 MCP 通道。

## OPT-059 附加到已在运行的目标进程（已否决 2026-11-03）

**想法**：不要求 QScope 启动目标程序，直接附着到一个已经在跑的 Python 进程上注入探针。

**否决理由**：探针的注入方式是 `PYTHONPATH` + `QSCOPE_AGENT=1` 环境变量，而环境变量只在
**进程启动那一刻**生效——已经跑起来的解释器改不了它的 `site` 阶段，也就 import 不到
`sitecustomize.py`。要真附加只能靠 `ptrace`/调试器注入这类手段，Windows 上没有等价且
安全的通道（`CreateRemoteThread` + `LoadLibrary` 是 C 扩展的路子，Python 侧没有干净做法）。

顺带三个边界也都不划算：① 谁负责停这个进程（不是我们启的，杀掉算谁的）；② 多实例会话隔离
（claim 文件按 `QSCOPE_SESSION` 分，外部进程没有）；③ 目标程序可能带着别的注入器在跑。

**用户结论（2026-11-03）**：「只指定我们选择的程序，从我们这启动就行」。

**替代路径**：目标没在跑 → 【启动注入】；已经在跑 → 直接【重新抓取元素树】（F5），
探针会在 2 秒定时对账里把新出现的窗口补进树。

## OPT-060 架构插件化（进行中，2026-11-06）

**目标**：PyQt / HTML 变成可下载、可删除的真插件（删了代码就不在），主壳只留 UI 骨架与
通用服务；设置里加「支持架构」页；依赖随功能包（WebView2 固定版、adb、MCP 用 embeddable Python）。

**完整计划**：`docs/plugin-architecture-plan.md`（已定决策 D1–D8、分期 P1–P4、验收、风险）。

**P1 已完成（2026-11-06）**：
- 菜单栏独立成行，首页可见；会话栏只在工程内显示（`MainWindow.SyncProjectGate`）。
- 首页禁用「运行 / 编辑」菜单、视图两个勾选项、「返回工程库」；启动注入在首页直接拒绝。
- 修正 `OpenProjectRecord`：Android 分支移到"确认离开 + 收尾"之后——此前从网页/PyQt 工程
  点「打开工程…」选 Android 目录会跳过收尾，网页未保存改动被静默丢弃、PyQt 进程残留。
- 验证：UiSmoke 113 项全过（新增 4 条首页断言）、Python 回归 26/26、解决方案 0 警告。

**下一步**：P2 抽 `QScope.Sdk`，PyQt / HTML 拆独立程序集。

**P2 进展（2026-11-06）**：`QScope.Sdk` 已抽出——节点模型（`UiNode` / `AndroidUiNode`）、
工程记录（`ProjectRecord` / `ProjectUiState` / `ProjectStats`）、元素分类（`ElementProfile` /
`UiNodeFacts`）与功能包契约（`IArchitecturePlugin` / `IModeSession` / `IProjectProbe` /
`IHostServices`）都在 SDK 里；宿主与 HostSmoke / WebSmoke / WebAcceptance / UiSmoke 改为引用。
验证：`dotnet build QScope.sln -warnaserror` 0 警告、UiSmoke 113 项、Python 回归 26/26。

**P2 第三步（2026-11-06）**：`WebBridge`（561 行）与 `inject/probe.js` 搬进功能包；
探测脚本改为嵌入资源（删包即删脚本），`EntryProbe` / `TaskTimeout` 下沉 SDK。
WebSmoke 改为引用功能包并从包内读脚本。验证：0 警告、UiSmoke 113、WebSmoke PASS、Python 26/26。

**P2 第四步（2026-11-06）**：`WebModeController`（1,784 行）与 `WebPatchDialog` 搬进功能包，
宿主 `host/QScope.Host/Web/` 目录消失。`IHostServices` 升到 apiVersion 2（弹窗 / 取色 /
历史回写 / MCP 快照），`MainWindow` 直接实现；`ChangeEdit/ChangeFile/ChangeEntry`、
`PropInput`、`DebouncedCommit` 下沉 SDK。HTML 链路的代码与资产已全部在包内，宿主只剩一个静态构造点；
P3 改成反射创建后即可物理删除。验证：0 警告、UiSmoke 113、WebSmoke PASS、Python 26/26。

**P2 第五步（2026-11-06）**：新建 `plugins/QScope.Arch.PyQt`（无 WPF 依赖），`ProbeSession`（636 行）
与 `ProbeCleanup` 搬出宿主；`ProjectStore.HistoryKeep` 改为 SDK 的 `HistoryPolicy.Keep`。
HostSmoke 对真实 PyQt 夹具跑通（注入 / 收树 / 预览 / 缩略图 / 历史 / 清理全 OK），
UiSmoke 113、WebSmoke PASS、Python 26/26、0 警告。剩余：`PythonLocator` 与属性面板、
包格式、P3 动态加载。

**P2 第六步（2026-11-06）**：`PythonLocator` 从 `MainWindow.PythonLocator.cs` 抽出（250 行 →
`QScope.Arch.PyQt.PythonLocator`），宿主只剩 27 行选文件动作；VSCode 路径查找也改走
`PythonLocator.WhereExecutable`。验证：HostSmoke PASS、UiSmoke 113、WebSmoke PASS、Python 26/26、0 警告。
剩余：PyQt 属性面板、包格式、P3 动态加载。

**P2 第七步（2026-11-06）**：包格式落地——两个包各带 `arch.json`；SDK 加 `ArchitectureManifestReader`
（解析 + apiVersion / 入口程序集校验）；`build/pack-arch.ps1` 产出 zip + sha256，并排除
`mode:"shell"` 的 `QScope.Sdk.dll`（避免契约类型双份）。HostSmoke 增加 6 条清单用例。
验证：0 警告、HostSmoke PASS、UiSmoke 113、WebSmoke PASS、Python 26/26。
边界结论：属性面板同时渲染安卓节点，属共享 UI，留在主壳；PyQt 包不含它。
剩余：给两个包各写 `IArchitecturePlugin` 入口（P3 动态加载的前提）。

**P2 第八步（2026-11-06）**：端口落地——`IArchitectureDescriptor`（清单 + 分型器）+ `ArchitectureRegistry`；
两个包各写 `Probe` / `Architecture`，清单从嵌入的 `arch.json` 读；分型与工程卡片徽标都改由注册表/清单决定。
apiVersion → 3。HostSmoke 增 7 条端口用例；新增 `docs/architecture-extension-points.md`。
验证：0 警告、HostSmoke PASS、UiSmoke 113、WebSmoke PASS、Python 26/26。
剩余：两包补 `IArchitecturePlugin.EnterAsync`；P3 动态加载。

**P2 第九步（2026-11-06）**：工具菜单新增「支持的架构…」（`ArchitecturesDialog`），按注册表清单展示
徽标/版本/id/主类型/入口程序集/依赖/优先级；新增包无需改窗口。UiSmoke 增 `dlg-16` 场景（114 项）。
验证：0 警告、UiSmoke 114、HostSmoke PASS、WebSmoke PASS、Python 26/26。
经验：GUI 测试（HostSmoke/WebSmoke/UiSmoke）必须串行跑，并行会互相拖到超时。

**P2 第十步（2026-11-06）**：SDK 新增 `ArchitecturePackageScanner`（扫描 `plugins/<id>/arch.json`，
只发现 + 校验、不加载程序集）；「支持的架构」窗口显示磁盘包与不可用原因；HostSmoke 架构用例 7 → 12 条。
验证：0 警告、HostSmoke PASS、UiSmoke 114、WebSmoke PASS、Python 26/26。

**P2 第十一步（2026-11-06）**：`build/ArchPacks.targets` 在构建后把包整理成 `plugins/<id>/`（与安装布局一致，
排除 SDK 与 pdb）；宿主与 UiSmoke 导入。开发态磁盘包可被扫描器识别，「支持的架构」显示两个"可用"。
验证：0 警告、UiSmoke 114、HostSmoke PASS、WebSmoke PASS、Python 26/26。
剩余：注册表切反射创建、`EnterAsync`、安装/卸载 UI。

**P2 第十二步（2026-11-06）**：`ArchitectureRegistry` 接扫描器 + 反射创建（内置优先、同 id 去重、
坏包隔离到 Rejected）；「支持的架构」显示来路与未加载原因；HostSmoke 架构用例 12 → 15。
验证：0 警告、HostSmoke PASS、UiSmoke 114、WebSmoke PASS、Python 26/26。
剩余：`EnterAsync`、去掉内置引用（真正可删）、安装/卸载 UI。

**P2 修正（2026-11-06，全量验收）**：`arch.json` 不再作 `CopyToOutputDirectory`（两个包同名，
宿主 publish 撞 NETSDK1152，发布失败）；清单只作嵌入资源，布局由 `ArchPacks.targets`（含 Publish 目标）
与 `pack-arch.ps1` 从源码复制。`dotnet publish` 已复测：发布目录含 `plugins/<id>/`，包内无 SDK。
另修：`minShellVersion` 以前只显示不校验，现在参与校验（非法版本号也拒绝），HostSmoke 增两条用例。

**P2 第十三步（2026-11-06）**：PyQt 包脱离主壳——SDK 增 `IProbeSession` / `AgentLocator`，`PythonLocator` 下沉 SDK；
主壳字段改接口、探针由注册表反射创建（缺失降级 `OfflineProbeSession`）；宿主 csproj 对 PyQt 改
`ReferenceOutputAssembly=false`，输出根不再有 PyQt dll。HostSmoke 补 VERSION 与包布局；UiSmoke 116 项。
验证：0 警告、四套测试全过、publish 成功且包布局完整。
未做：`EnterAsync` 与 HTML 去静态引用（Web 会话抽象是前提）。

**P2 第十五步（2026-11-06）**：多架构/多工程稳定性——`MissingReason(kind)` 让缺包提示可解释
（打开工程/启动注入前拦截）；HostSmoke 增「同架构多工程」7 条用例（A/B 目录、换入口、进程退出、
PID 不同、数据目录隔离）；UiSmoke 119。验证：0 警告、四套全过。

**P2 第十七步（2026-11-06）**：安卓拆包第一步——新建 `QScope.Arch.Android`，迁入 12 个服务文件
（约 2300 行）；`McpSession` 下沉 SDK；测试钩子用 InternalsVisibleTo。宿主暂仍静态引用。
验证：0 警告、UiSmoke 119、HostSmoke PASS、WebSmoke、Python 26。
剩余：对话框、工作区、MCP 钩子、打包与 prober、去静态引用。

## OPT-061 安卓链路的三个遗留缺陷（待做）

> 安卓整体押后到「完全优化安卓」时处理。这里只留证据，避免下次重新查一遍。

1. **异步回调不回查模式/代数**：`ReloadAndroidTree`（MainWindow.AndroidWorkspace.cs:167-189）
   与 `OnAndroidTapped`（:92-110）在 await 之后直接清空/填充 `_rootList`，没有
   `_mode == "android"` 或 generation 校验。刷新期间切工程会把安卓节点灌进当前树
   （首帧 PyQt 树到达后 `MergeNodes` 才会清掉）。对照：PyQt 有 `CanApplySessionCallbacks`，
   网页有 `IsActive` 双检。
2. **触摸拾取未收尾**：`OnClosing` 的 `mustWait` 只看 `_session.IsRunning` 与 browserLive
   （MainWindow.xaml.cs:2849-2857），不看 `_touchPick.IsRunning`；关窗不显式停
   `adb shell getevent`，靠管道断开自愈。
3. **adb dump 并发覆盖**：`_android.Load()` 无并发保护，`Dump` 用固定远端路径
   `/sdcard/qscope_dump.xml`（AndroidUiDump.cs:125）；触摸拾取与手动刷新同时触发会
   互相覆盖 dump 文件，两个后台线程也会同时 Clear/Add 同一个 RootList。

（原先的第四条"安卓入口绕过收尾流程"已在 OPT-060 的 P1 修复，不再列出。）

## OPT-062 WPF 两个测试项目长期不在解决方案内（已完成 2026-11-08）

**动机**：`QScope.Arch.Wpf`、`WpfSmoke`、`WpfHostSmoke` 三个项目建好了，但 `QScope.sln` 里没有。
后果有三个：VS 里看不见；`dotnet build QScope.sln` 靠宿主的 `ProjectReference`（`ReferenceOutputAssembly=false`）
才顺带编到 WPF 包；两个测试**从未进过 `-warnaserror` 闸门**——README 写着「0 警告」，
这两个项目里其实一直有 9 个错误：

- `WpfHostSmoke` 7 处 `CS8632`：项目 `Nullable=disable` 却写了 `string?`；
- `WpfSmoke` 2 处 `CS8602`：`Task.Wait(TimeSpan)` 返回 true 后直接解引用 `.Result`。

**方案要点**：`dotnet sln add ... --solution-folder`（不手改 GUID，避免配置映射漏项）把三个项目
挂到现有 `plugins` / `tests` 文件夹下；把 `WpfHostSmoke` 改成 `Nullable=enable` 与其他 14 个项目对齐；
`WpfSmoke` 两处改成 `Result?.Contains(...) == true`；`Field()` 保持 `object` 返回（调用方全是强制转换，
放宽成 `object?` 会炸出 27 个 `CS8600`），在方法内用 `!` 收口并注明约定。

**验收方式**：`dotnet build QScope.sln -c Debug -warnaserror` → 0 警告 0 错误；
`tests/WpfSmoke`、`tests/WpfHostSmoke` **执行**仍需真实桌面会话，尚未并入 CI（不要当成已跑过）。

**待定问题**：把需要桌面的四套烟测（Host/Web/Ui/WPF）纳入 CI 需要自托管 runner 或用
`CreateDesktop` 会话，成本高；当前只保证「能编译」。


## OPT-064 QPlainTextEdit / QTextEdit 的「文本」行能编辑但改不动（已完成 2026-11-08）

**现象**：属性面板对所有控件的「文本」行统一发 `SET:<id>:text:<v>`
（`MainWindow.Props.cs:381`）。探针 `apply_set` 的 `text` 分支只找 `setText`：

- `QTextEdit` **有** `setText`（等价 setHtml），能改；
- `QPlainTextEdit` **没有** `setText`，只有 `setPlainText`；
- 于是落到 `set_custom_text()`，适配器不认它 → `raise ValueError("... has no editable text property")`。

结果：面板给了一个可编辑的多行文本框，改完不生效（探针抛错，树里文本不变）。
`plainText` 属性也没救——它的分支同样只找 `setText`。

**违反的承诺**：README「改不了的属性（下拉框当前项、分组框标题等）明确标**只读**，
不会让你改完才知道改不了」。

**实现**（`agent/qscope_probe/runtime.py`，两处）：
1. `text` 分支在 `setText` 缺席、且不是窗口时，回退 `setPlainText(value)`；
2. `plainText`（「清除格式」用）同样先算去标签后的纯文本，再按
   `setText` → `setPlainText` → `setWindowTitle` 顺序分派，不再只认 `setText`。

选"修探针"而不是"标只读"：多行文本是常见编辑目标（日志框、配置面板、脚本编辑器），
标只读等于承认能力缺失。

**验收方式**：
- 单点：`SET:<id>:text:多行已改` 打到 `QPlainTextEdit` → 树里 `name` 由
  `多行文本\n第二行` 变成 `多行已改`（实测通过）；
- 整套：`acceptance_pyqt_project.py tests/fixtures/pyqt_demo` → 候选恢复为 6 个
  （含 `QPlainTextEdit`），**33/33 PASS**。

**边界（没变，别误解）**：改得动 ≠ 写得回。若源码里 `QPlainTextEdit()` 构造时没有文本、
也没有 `setPlainText(...)` 调用，`PATCH_ALL` 会记 skipped
（「构造处与 setText 均未找到可替换的字符串字面量」）——这是回写闸门的正常拒绝，
不是本次修复的遗漏。

## OPT-065 WebAcceptance 找的是搬走的 probe.js 路径（已完成 2026-11-08）

**动机**：`WebAcceptance` 拼的是 `host/QScope.Host/Web/inject/probe.js`——插件化后该目录
已不存在（README 也写了「宿主 Web/ 目录已不存在」），`WebSmoke` 跟着改到了
`plugins/QScope.Arch.Html/inject/probe.js`，验收脚本漏改。

**后果**：整套验收在第一步就 `exit 64 / 未找到 probe.js`，等于**从来没跑起来过**，
而它不在 CI 里，所以没人发现。

**方案要点**：路径改成与 WebSmoke 一致，并加注释说明为什么在 `plugins/` 下。

**验收方式**：`WebAcceptance.exe demo-web` → `WEB_ACCEPTANCE PASS（节点 46，源码可定位 46）`。

## OPT-066 acceptance_pyqt 三处脚本缺陷造成 3+1 个假红（已完成 2026-11-08）

**动机**：拿 `tests/fixtures/pyqt_demo` 跑验收，得到 3 个红，看起来像产品坏了。逐个追下去
全是**脚本自己挑错了目标**：

1. **候选集含 QGroupBox / role=Group**：分组框标题产品明确标只读（面板不给编辑），
   脚本却把它当"可改文本"的目标 → 断言必红，且连带阶段二「没有检测到任何改动」→ 0 edits。
2. **每个源文件只取 1 个候选**：单文件工程只剩 1 个目标，而这个目标的创建语句恰好是
   `layout.addWidget(QLabel(...))`（同行多调用），回写闸门按设计拒绝 → 整条回写链路无目标。
3. **`改动落在目标文件里` 断言写死 `>= 2`**：单文件工程不可能产出 2 个文件，永远红。
   改成按"目标里实际有几个不同源文件"判断。

**方案要点**：候选集剔除 Group；每个文件先取 1 个、再用同文件其余候选补足 limit；
文件数断言改成 `min(实际目标文件数, 2)`；`QPlainTextEdit`/`QTextEdit` 暂排除（指向 OPT-064）；
源码定位覆盖率阈值从 50% 降到 30% 且加绝对条数 `>= 10`（50 个控件的小样本实测 46%~54% 来回跳）。

**验收方式**：连跑两次 `acceptance_pyqt_project.py tests/fixtures/pyqt_demo` → 均 33/33 PASS。

**待定问题**：这些断言在**真实大工程**上的行为还没复测（本机 `cecece/` 已在 .gitignore 里排除）。
下次有真实工程时补一轮，重点看覆盖率与多文件回写。

## OPT-067 非致命 WebView2 子进程退出被写成「浏览器进程崩溃」（已否决 2026-11-08）

**当时的判断**：`WebBridge.cs:175` 的 `ProcessFailed` 一律 `OnBrowserFailed`，
日志文案「浏览器进程崩溃」，而 `UtilityProcessExited` 并不致命。

**复核结论（记录错误，保留条目免得下次重查）**：
- 产品文案其实是**对的**：`BrowserFailureThrottle.Format` 输出「内嵌浏览器进程异常（kind）」，
  致命时才由 `WebModeController` 把状态栏设成「浏览器已崩溃」并置红点；
  非致命只按节流写日志，不影响界面状态。
- 「浏览器进程崩溃」这七个字只出现在 `tests/WebSmoke/Program.cs` 的自建 WebView2 里
  （测试自己订阅 `ProcessFailed` 打印，且该测试**故意**加了 `--disable-gpu`，
  工具进程退出属预期噪声）。当时只在产品代码里 grep 到注释，把测试输出误当成了产品日志。

**顺手改的**：WebSmoke 那行打印改成「进程故障事件（非致命也打印）」并注明原因，
避免以后看日志的人重复我这次的误判。

**教训**：判断"日志文案有问题"之前，先确认那行字到底是谁打的——产品日志、测试脚手架、
还是被测程序的输出。

## OPT-068 CI 闸门加 WebAcceptance（已完成 2026-11-08）

**动机**：`WebAcceptance` 在插件化之后一直拼着已删除的 `host/QScope.Host/Web/inject/probe.js`，
第一步就 `exit 64`，而它不在 CI 里，所以**坏了很久没人知道**（见 OPT-065）。
「验收工具自己坏死」这种事，只有门禁能自动发现。

**为什么它可以进 CI 而别的不能**：它起的是 WebView2，但用
`--disable-gpu --use-angle=swiftshader --disable-gpu-sandbox` 软件渲染，不需要可见桌面；
`windows-latest` 预装 WebView2 Runtime。相比之下 HostSmoke 要注入并驱动真实 PyQt 进程、
UiSmoke / WpfSmoke / WpfHostSmoke 要真实 WPF 渲染与会话，托管 runner 上不可靠。

**方案要点**：`.github/workflows/ci.yml` 在 Python 回归之后加一步
`.\tests\WebAcceptance\bin\Release\net8.0-windows\WebAcceptance.exe demo-web`，
`timeout-minutes: 5`；文件头注释同步说明"为什么是这三样"。

**验收方式（本地模拟，非 CI 实跑）**：
- `dotnet build -c Release -warnaserror` → 0/0（CI 用的就是 Release）
- 按 CI 顺序连跑：`run_all.py` → 28/28，`WebAcceptance demo-web` → PASS（节点 46）
- YAML 解析：7 个步骤，新步骤在末尾

**待定问题**：**尚未在真实 GitHub runner 上跑过一轮**。首次推上去若红，优先看两处：
① 找不到 `probe.js`（说明插件目录没跟着 publish）；② WebView2 初始化失败（runner 镜像差异）。
两种情况日志里都会有明确一行，别先怀疑产品。

## OPT-069 测试临时目录只增不减（已完成 2026-11-08）

**动机**：跑完测试顺手看 `%TEMP%`，发现三类目录各 79 份、合计约 **1.2GB**：

| 前缀 | 来源 | 单份 | 累积 |
|---|---|---|---|
| `qscope_websmoke_<guid>` | WebSmoke 主 WebView2 数据目录 | 5.4MB | 428MB |
| `qscope_ws_url_<guid>` | WebSmoke「按网址打开」用例 | 5.6MB | 445MB |
| `qscope_ws_udf_<guid>` | WebSmoke「同目录二次初始化」用例 | 4.3MB | 336MB |
| `qscope-git-test-<8位>` | HostSmoke 的 git 集成用例 | 18KB | 2.1MB × 117 |

产品本身没问题：`WebBridge` 用的是固定目录 `%APPDATA%\QScope\webview`，会被 WebView2 复用，
不累积。问题全在测试脚手架。

**根因（两个，都值得记）**：
1. **WebSmoke** 每次运行都 `Guid.NewGuid()` 新建目录，三处都没有清理代码；
2. **HostSmoke** 其实有 `finally { Directory.Delete(gitTmp, true); }`，但 git 的
   `.git/objects/**` 全是**只读文件**，`Directory.Delete(recursive: true)` 抛
   `UnauthorizedAccessException` 后被 `catch { }` 静默吞掉——**清理代码写了，从来没生效过**。
   这类「有清理但被异常静默吃掉」比「没写清理」更难发现。

**方案要点**：
- WebSmoke：三处改成固定目录（`qscope_websmoke_data` / `qscope_ws_url_smoke` /
  `qscope_ws_udf_smoke`）+ 运行前清空。冒烟本来就不能并行，固定名不引入新约束。
- HostSmoke：新增 `ForceDeleteDir()`（递归清只读位再删），并在每次运行前清掉上次残留；
  仍用 GUID 建目录——固定名在句柄未释放时会复用脏仓库，让断言失真。
- README：修正「用 `grep "catch { }"` 找不到任何一处空的 catch」这句不实承诺，
  如实写成 37 处一行式清理属降级、原因在语句本身。

**验收方式**：HostSmoke 前后 `qscope-git-test-*` 计数 **118 -> 0**，`HOSTSMOKE PASS`；
WebSmoke 重跑 `WEB_SMOKE PASS`，新目录只剩 3 个固定名。

**待定问题**：历史残留（1.2GB）还在 `%TEMP%` 里，需要手动清一次；之后的运行不再增长。

## OPT-070 干净发布的 dist 里网页模式必坏（已完成 2026-11-08）

**发现过程**：重打 dist 时注意到新旧产物体积差 160MB（171MB / 588 文件 vs 7.9MB / 125 文件），
顺着查到两个独立问题。

### 问题一：`start.bat publish` 与安装器脚本的发布参数不一致

- `build/build_installer.ps1:47`：`dotnet publish ... -r win-x64 --self-contained true`（自包含，169MB）
- `start.bat` 的 `:publish`：`dotnet publish ... -c Release`（**框架依赖**，7.9MB）

后者产出的包要求目标机装 .NET 8 Desktop Runtime，而 README 当时也这么写；
但**实际发给用户的 1.3.12 安装包是 50.6MB，即自包含版**。两个说法并存了很久。

### 问题二（更严重）：WebView2 的 native loader 不在探测路径上

`WebView2Loader.dll` 随 Html 包放在 `plugins/qscope.arch.html/runtimes/win-x64/native/`。
.NET 的 native 探测只认「应用基目录 → PATH → 系统目录」，**不认 runtimes/ 布局**；
主壳用 `Assembly.LoadFrom` 加载包，能解析托管 dll，但 native 解析不到。

实测（写了个 20 行探针，在 dist 目录里 `NativeLibrary.Load("WebView2Loader.dll")`）：

| 产物 | 结果 |
|---|---|
| 按 `start.bat publish` 干净发布 | `loader : FAIL DllNotFoundException` |
| 旧的 dist（根目录有残留） | `loader : OK` |

旧 dist 根目录那 7 个 WebView2 dll 的时间戳是 **09-21**，而 `QScope.exe` 是 11-07——
说明它们是插件化之前主壳直接引用 WebView2 时留下的，之后一直被「publish -o 不删多余文件」
保着。**1.3.12 的网页模式能用，是运气不是设计**：任何人做一次干净发布就会拿到坏包。

### 修复

1. `plugins/QScope.Arch.Html/NativePathBootstrap.cs`（新增）：把包内 `runtimes/<rid>/native`
   加进进程 PATH；由 `WebBridge` 静态构造调用（一定早于 `CreateWebView2Environment`）。
   刻意不用 `[ModuleInitializer]`——库里的模块初始化器触发 CA2255，而基线是 0 警告。
2. `start.bat` 的 publish 补 `-r win-x64 --self-contained true` 并加注释说明为什么必须显式；
   运行时提示从「需要 .NET 8」改为「本包自包含，无需 .NET」。
3. README 三处依赖表述统一成「不需要 .NET 8 Desktop Runtime（发布包自包含）」。

### 验收（全部实测）

- 干净发布 + 探针：`bridge 静态构造已执行` / `loader : OK`（修复前是 FAIL）
- 最终 `dist/QScope`：584 文件 / 169MB，根目录**零** WebView2 dll，包内有 loader
- `build_installer.ps1` 重打：**50.6MB**，ISCC 编译成功，与 1.3.12 同规格
- Html 包重打 `.qs`（因为包内代码变了，不重打会让用户装到旧代码）
- 构建 `-warnaserror` 0/0；UiSmoke 140、HostSmoke 353、acceptance 33、run_all 28 均沿用本轮前面结果

**教训**：构建成功 ≠ 产物可用。这条只有把产物当黑盒跑一遍才会暴露——
恰好 CI 不覆盖发布，`start.bat publish` 也没有任何断言。

## OPT-071 功能包的依赖靠"撞运气"打包（已完成 2026-11-08）

**动机**：做框架包体检时发现，包目录里有没有依赖，取决于该依赖碰巧有没有 buildTransitive
targets，而不是项目配置。

- **HTML 包**：`Microsoft.Web.WebView2` 的 SDK targets 会强制复制文件，所以包里有全套；
  同包的 `System.Drawing.Common` 是纯库、没有 targets，就一直没进包。
- 换句话说，**任何人给包加一个普通 NuGet 依赖，都会静默漏包**。

**根因**：`ArchPacks.targets` 把各包的 `bin\<Config>\net8.0-windows\**` 整体拷进包目录，
而 .NET 类库项目的 `CopyLocalLockFileAssemblies` 默认 `false` —— NuGet 运行时依赖不进 bin。

`build/pack-arch.ps1` 那条链路（`dotnet publish`）反而正常：publish 有独立的依赖收集逻辑，
不受这个开关影响。所以受影响的只有 **dist / 安装包里的包目录**，也就是用户实际装到的那份。

典型表现：包里少了某个纯托管依赖，运行到相关功能时 `FileNotFoundException`；如果调用处
包了 try/catch，就退化成"功能静默失效"——不报错、不崩溃，只是那个按钮没反应。

**方案要点**：
1. PyQt / HTML / WPF 三个包的 csproj 加 `<CopyLocalLockFileAssemblies>true</...>`，
   让 bin 带上自己的 NuGet 运行时依赖，ArchPacks 照原样拷即可。
2. `pack-arch.ps1` 加依赖完整性断言：读包内 `deps.json` 的 `targets`，把每个库的
   `runtime` / `runtimeTargets` 文件按**文件名**在包里找，缺一个就抛错并指名道姓。
   判据用 deps.json 而不是"包名 = dll 名"——WebView2 的装配名是拆开的（Core/WinForms/Wpf），
   按包名找必然误报（第一版就是这么翻车的）；`lib/net8.0/` 这类路径前缀也只能靠 Leaf 比对。
   校验时跳过 `mode: shell` 的依赖（QScope.Sdk 由主壳提供，2.5 步已从包里剔除）。

**验收**：
- HTML 包目录：`System.Drawing.Common.dll` 从"缺"变为"在"；`.qs` 17 个文件，含该 dll
- PyQt / WPF 包目录结构不变（它们没有第三方依赖）
- `pack-arch.ps1 -Arch html` → `[pack] 依赖完整：8 个库的运行时文件都在包内`
- 构建 `-warnaserror` 0/0；WebSmoke PASS
- **负向验证未真正触发**：把开关改回 false 后断言仍通过，因为 publish 自带依赖收集。
  这条断言在当前架构下属保险丝，防的是"将来有人把打包改成只拷 bin"。

## OPT-072 full_workflow 偶发失败（已修复 2026-11-08）

**现象**：`tests/test_full_workflow.py` 在一次运行里报
`FULLWF FAIL: 源码中未写入 RepoPulse666`，紧接着连跑四次全部 PASS。

**已排除**：不是 2026-11-08 那次 `runtime.py` 文本修复引入的回归——临时回滚到修复前跑一次是
PASS，修复后又连跑三次也全 PASS。两次 PASS 的补丁内容一致（text 那处 edits 都生成了
带 span 的富文本替换）。

**推测**（未证实）：测试固定等 `time.sleep(0.9)` 发下一个 `SET`，如果某次渲染/事件循环被拖慢，
text 那次 SET 可能还没落到控件上就去抓树、算补丁了，于是补丁里少了 text 这一处，
`edited` 与断言都对不上。属于**时序依赖**，不是产品缺陷。

**方案要点**：把"发 SET → 等固定时间"换成"发 SET → 轮询树直到该属性变成期望值（带超时）"。
测试里的 helper 已经有 `read_until`，扩一个按属性轮询的版本即可。

**为什么先不做**：它不在 `run_all.py` 里，不影响日常回归；修它要改测试的等待模型，
有把稳定通过的用例改坏的风险。等下次专门收拾测试稳定性时一起处理。

**顺带记**：这个脚本用 `tempfile.mkdtemp` 且不清理，2026-11-08 已在 `%TEMP%` 清出上百个
`qscope_full_*`；本次已补 `atexit` 清理。

## OPT-073 WpfHostSmoke 偶发失败：改文本后树里保持新值（已修复 2026-11-08）

**现象**：2026-11-08 补跑时 3 次里有 1 次失败，失败项
`[FAIL] 面板：改文本后树里保持新值（不弹回）：WPF 探针样本`，其余 34 项全过；
紧接着连跑两次都是 `WPFHOSTSMOKE PASS（35 项）`。

**和 OPT-072 是同一类**：测试在"发命令 → 等固定时间 → 断言"之间靠 sleep 对齐，
而不是轮询到期望状态。慢机器或偶发的渲染抖动就会踩空。

**为什么值得管**：这条失败恰好落在最核心的承诺上——「改完立刻看到，不弹回」。
如果它本身是 flaky 的，那这个承诺的回归保护就是虚的：真出问题时可能被当成噪声忽略，
也可能在一次正常改动里误报。

**方案要点**：`WpfHostSmoke` 里那几处 `Thread.Sleep` / `await Task.Delay` 改成
"轮询树直到属性等于期望值（带 2s 超时）"，超时再失败，并把最后一次树内容打进日志。

**建议时机**：和 OPT-072 一起做，都是"测试等待模型"的问题，一次改完一轮验证。

**实际做法（2026-11-08）**：根因比预想的更具体——用例等的是 `treeCount > before`，
而"树计数 +1"可能是另一次推送（选中态、预览刷新），目标节点的 Name 还没更新就断言了。
改成 `PumpUntil(() => TxtTitle.Name == "面板改的", 8000)` 后连跑三次全过。

**验收**：改动前后各跑 3 次，改后 3/3 PASS（35 项）；HostSmoke 的 `WPF 面板` 相关项仍全过。

---

## OPT-074 功能包缺失时的降级实现零覆盖（已完成 2026-11-08）

**问题**：`OfflineProbeSession`（47 行）与 `OfflineWebModeController`（70 行）存在的唯一理由是
"删掉某个包之后主壳还能起来，别让用户看到崩溃弹窗"，但**从来没有测试**。
要验证只能手动把 `plugins/qscope.arch.html/` 改名再启动——没人会这么做。

**做法**：HostSmoke 链入这两个源文件（它们零依赖、纯接口实现），新增 10 项断言：
- PyQt 侧：`Start` 返回 false 而非抛、`IsRunning=false`、截图 false、`WaitForLog` 为 null、
  `Stop`/`SendCommand`/`StopAsync` 不抛
- HTML 侧：右侧面板给出「未安装」文案而不是空白、`IsActive`/`IsBrowserReady` 为 false、
  `OpenUrl` 返回 false、树为空、面板上每个操作都不抛

**踩到的坑（值得记）**：`OfflineWebModeController` 在**构造函数里**就 `new TextBlock()`，
WPF 控件要求 STA，而 HostSmoke 主线程是 MTA → 直接抛 `InvalidOperationException`。
测试里必须把这段丢到 STA 线程。
**顺带暴露一条隐含约束**：主壳必须在 UI 线程创建这个降级实现，非 UI 线程创建会崩。
主壳当前是在 UI 线程创建的，安全；但这条约束此前没有任何地方写着。

**验收**：`HOSTSMOKE PASS（… / offline-fallback ok）`，10 项断言全过。

## OPT-075 探针高频 dump 时 os.replace 抛 PermissionError（已修复 2026-11-08）

**症状**：能力矩阵脚本每 120ms 改一个属性，探针日志成片
`QSCOPE=log SET text error: ... dump error: PermissionError(13, 'Permission denied')`，
表现是「改了但树里没变」，看起来像探针改写失败。

**根因**：探针用「写 `.tmp` + `os.replace`」做原子替换，而宿主同时在读同一个树文件。
Windows 上目标文件被共享读时替换仍可能失败，且失败发生在 dump 内部被 try 吞掉，
只留一行日志——用户侧看不到，只觉得"改了没反应"。

**修复**：`_atomic_write` 对 `os.replace` 加 6 次 ×20ms 重试（对方读盘是毫秒级的）。

**为什么之前没暴露**：正常交互 1~2 秒才改一次，撞不上；只有高频读写才必现。

**残留**：`dump()` 内部仍把异常吞成一行日志。若将来还要更强的可观测性，
应该把 dump 失败计数暴露到 `QSCOPE=state` 里，让宿主能感知"树是旧的"。
