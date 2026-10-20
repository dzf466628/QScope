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
| OPT-001 | 元素分类驱动的属性面板 | 两模式 UI 架构 | 高 | 进行中（第 1 步 `d8cc69b`，4 个问题待拍板） |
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

**第 4 步（未做）**：类别用于树图标与过滤（见 OPT-006）。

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
