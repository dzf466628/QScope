# QScope · PyQt UI 探测器

把一个 PyQt6 桌面程序**正常启动、独立运行**，在一旁实时列出它的**所有窗口、所有 UI 元素**；
点树或开拾取即可定位控件、看属性、改外观/布局，并能把改动**一键回写到源码**。

面向**不懂代码的小白**：界面全中文，改颜色用取色器、改布局填数字，所见即所得。

- 主壳：**WPF / C# / .NET 8**（深色主题，玫红主色）
- 探针：**Python，零第三方依赖**（注入到目标进程内运行）
- 通信：stdin 发命令、stdout 发短通知、`%TEMP%` 原子 JSON 传大数据 —— **无端口、无第三方包**

---

## 一、使用步骤

1. 双击 `start.bat`（启动前自动增量编译 WPF 壳，保证运行的永远是最新代码）。
   - `start.bat --no-build` 跳过编译直接启动（秒开）；`start.bat --build` 强制重建。
   - 构建需 **.NET 8 SDK**，运行需 **.NET 8 Desktop Runtime**（SDK 已内含）。
     缺失时脚本会提示：https://dotnet.microsoft.com/download/dotnet/8.0
   - dotnet 探测顺序：PATH → Program Files → Program Files (x86) → `%LOCALAPPDATA%\Microsoft\dotnet`，
     用户级安装也能识别，并会自动补 `DOTNET_ROOT`。
   - 双击一闪而过/起不来时，在 cmd 里手动运行 `start.bat` 看报错；
     出现 `0x80008083` 即缺少 .NET 8 Desktop Runtime。
2. 点【选择工程文件夹】，选 PyQt 工程根目录（含 `main.py`）。
   - 自动识别工程内 `.venv` / `venv` / `env` 虚拟环境；没有则按注册表、常见安装目录、
     py launcher、PATH 顺序探测全局 Python，也可点【更改】手选。
3. 点【启动并注入】。工具先结束同工程残留进程，再以**环境变量注入**方式启动目标程序，
   目标程序的原生窗口照常出现，工程文件一个都不会被改动。
4. 左侧树立即出现「主窗口 / 对话框 / 悬浮窗 / 菜单」等全部顶层窗口及完整控件层级。
5. 在目标程序里正常操作（打开设置、右键菜单……），**新窗口一出现就自动进树**。
6. 两种定位方式：
   - 点左侧树节点 → 右侧看全部属性，目标窗口上画框，并可【在 VSCode 中打开】源码行；
   - 点顶部【拾取控件】→ 到目标窗口点任意控件（点击被拦截，不触发业务）→ 自动选中树节点。
7. **改属性**：在右侧直接改文本、颜色、字号、加粗、布局边距/间距/拉伸，**实时预览**。
8. **保存**：改完点顶部统一的【保存修改到源码】→ 弹出「旧 → 新」差异预览 →
   确认【保存修改】才真正写文件；写前会校验源码没被外部改动。
9. 顶部搜索框可按 objectName / 类名 / 文本过滤；勾选【显示 Qt 内部窗口】可看 Qt 自建隐藏窗口。
10. 【停止】结束目标程序；关闭工具窗口也会自动收尾。

---

## 二、整体架构与思路

QScope 分两部分：**主壳（宿主）** 在目标进程之外，负责界面和进程管理；
**探针**被注入到目标 Python 进程之内，负责真正地枚举和操作控件。

```
┌─────────────────────────────┐         stdin 命令           ┌──────────────────────────────┐
│      主壳  QScope.exe        │  ───────────────────────────▶ │   目标进程  python main.py    │
│   WPF / C# / .NET 8          │                               │  （探针 qscope_probe 注入）    │
│  树 + 属性面板 + 日志         │  ◀─────────────────────────── │                              │
└─────────────────────────────┘         stdout 通知            └──────────────────────────────┘
                 ▲                                    │
                 │ 读 %TEMP%\QSCOPE_*.json            │ 写（原子）
                 └────────────────────────────────────┘
```

### 零侵入注入原理（不改被测工程一个字）

```
主壳启动子进程 python main.py，只设置环境变量：
   PYTHONPATH  = <QScope>\agent   （追加，不覆盖原有值）
   QSCOPE_AGENT=1
   QSCOPE_WORKDIR=<工程根>
   QSCOPE_SESSION=<随机会话>
        │
        ▼
Python 启动的 site 阶段自动 import agent\sitecustomize.py
        │
        ▼
monkey-patch QWidget.__init__      → 每个控件诞生时抓调用栈，记录源码 file:line
monkey-patch QApplication.__init__ → App 就绪后挂载运行时 ProbeRuntime：
        ├─ app.installEventFilter（捕获窗口 Show/Hide/Close；激活态不入树）
        ├─ topLevelWidgets() 全量枚举 + 2 秒定时对账（双保险，防漏窗口）
        ├─ 拾取 / 高亮 overlay（一个置顶透明窗，在控件外画框）
    └─ stdin 长度帧命令线程（见下）
```

- 被测工程目录里**不落任何文件、不改一行源码**，探针代码全部在 `QScope\agent`。
- 进程结束后探针状态消失，会话快照保留在 `%TEMP%` 供诊断；会话使用 claim 文件避免子 Python 进程重复注入。

### 通信协议

| 通道 | 内容 |
|---|---|
| 主壳 → 探针（stdin） | `TREE` 立即重抓；`PICK_ON` / `PICK_OFF` 拾取开关；`SELECT:<id>` 选中；`SET:<id>:<属性>:<值>` 实时改；`SETSEG:<id>:<片段索引>:<属性>:<值>` 独立修改富文本片段；`PATCH:<id>` 生成单控件补丁（协议保留，宿主当前统一走 `PATCH_ALL`）；`PATCH_ALL` 汇总所有改动；`APPLY` 落盘；`CLEAR` 清高亮；`QUIT` 退出 |
| 探针 → 主壳（stdout） | `QSCOPE=ready/tree/click/patch/log session=<会话> ...` 短通知，主壳校验会话后再去读对应 JSON |
| `%TEMP%` JSON | `QSCOPE_tree_<会话>.json`（控件树）、`QSCOPE_click_<会话>.json`（选中节点）、`QSCOPE_patch_<会话>.json`（源码补丁），均为「先写临时文件再替换」的原子写；不同实例不会互相清理文件 |

### 实时改 + 统一保存的设计思路

1. **先改、实时预览**：属性面板的每次编辑发一条 `SET`，探针立即在运行中的控件上生效
   （颜色/字号/加粗通过注入一段 `setStyleSheet` 的 CSS 实现，首次会备份原始 QSS），
   并把改动记进 `_user_changes`，然后重抓整树，界面马上反映新值。
2. **统一保存**：顶部一个【保存修改到源码】发 `PATCH_ALL`，探针把 `_user_changes` 里
   所有控件的改动，用 **AST 解析源码**定位到对应行，生成「旧 → 新」补丁，弹窗预览。
3. **确认才落盘**：点【保存修改】发 `APPLY`，探针按行倒序写文件，写前重新读盘校验，
   源码被外部动过就安全中止，不会覆盖你的新改动。

---

## 三、每个文件的作用

### 探针 `agent/`（注入到目标进程，零第三方依赖）

| 文件 | 作用与思路 |
|---|---|
| `sitecustomize.py` | **自动入口**。Python 启动的 site 阶段会自动 import 同名模块；仅当 `QSCOPE_AGENT=1` 才激活，把自身目录加入 `sys.path` 后调用 `bootstrap.install()`。任何异常都只打印、不影响目标程序启动。 |
| `qscope_probe/__init__.py` | 包标识与版本号。 |
| `qscope_probe/bootstrap.py` | **注入起点**。monkey-patch `QWidget.__init__`：控件诞生时用 `traceback.extract_stack()` 抓调用栈，定位到工程内源码的 `file:line`（存进 WeakKeyDictionary，控件销毁自动清）；patch `QApplication.__init__`：App 就绪后 new 一个 `ProbeRuntime` 并启动。 |
| `qscope_probe/runtime.py` | **运行时核心**。命令分发、多窗口发现与定时对账、`SELECT`/`SET`/`PATCH`/`PATCH_ALL`/`APPLY` 处理、实时改属性（几何/文本/颜色/字号/加粗/布局）、拾取（含 ≤3px 薄元素邻域吸附）、高亮 overlay、事件过滤器、stdin 线程与三个定时器。 |
| `qscope_probe/serializer.py` | **序列化**。把每个控件转成纯数据：类名/角色/objectName/文本（富文本另存并拆成 `richSegments`）、几何与屏幕坐标、可见/启用/选中状态、字体、最终生效的前景/背景色、QSS、自己管理的布局与父布局参数（边距/间距/拉伸）、源码位置；并枚举全部顶层窗口。 |
| `qscope_probe/source_patch.py` | **源码回写**。用 AST 把运行时改动映射回源码行：文本（含多行拼接整块替换）、绝对定位几何、颜色/字号/加粗（改/插 `setStyleSheet`）、布局（由 `布局.addWidget(控件)` 反推归属，改边距/间距/拉伸，缺语句则补行）。按字节处理中文列偏移，按行倒序落盘，写前校验；编码自动识别并保持（UTF-8 含 BOM / GBK / GB18030）。 |

### 主壳 `host/QScope.Host/`（WPF / .NET 8）

| 文件 | 作用与思路 |
|---|---|
| `QScope.Host.csproj` | 工程配置：net8.0-windows、启用 WPF、`ApplicationIcon` 指向 `Assets/QScope.ico`，并把 Logo 图片作为 Resource 打包。 |
| `App.xaml` | **全局视觉资源**：深色配色（深灰底 + 白字 + 玫红主色）、按钮（平滑悬停 + 按压缩放）、拾取开关、文本框、TreeView 及自绘 TreeViewItem 模板（展开三角 + 选中玫红整行）、动画勾选框、深色气泡、纤细滚动条、圆角分组框等样式。 |
| `App.xaml.cs` | **全局异常兜底**：UI 线程异常写 `%APPDATA%\QScope\crash.log` 并弹窗，避免程序无声崩溃。 |
| `MainWindow.xaml` | **主界面布局**：顶部会话栏（选工程 / Python / 启动 / 停止 / 重抓 / 拾取 / 保存 / 内部窗口开关 / 状态点）、左侧控件树（含搜索框）、右侧属性检查器、底部日志。 |
| `MainWindow.xaml.cs` | **主界面逻辑**：渲染控件树（保留展开/选中、虚拟化下延迟恢复选中）、渲染属性面板并为各类属性生成编辑器（文本框、数字框、颜色块+取色器、加粗勾选、边距/间距/拉伸）、提交 `SET`、发 `PATCH_ALL`、渲染差异预览窗、工程/Python 探测、设置还原与保存。 |
| `Models/UiNode.cs` | **数据模型**：`UiNode`（控件节点，含显示标题/图标等绑定字段）、`TreeSnapshot`、字体/布局/尺寸模型、`PatchEdit`（一条改动，含多行 `EndLine`）、`SourcePatch` 与多文件补丁 `MultiFilePatch`。 |
| `Services/ProbeSession.cs` | **进程与会话管理**：定位 agent 目录、按命令行匹配清理同工程残留进程、以环境变量注入启动目标程序、收发长度帧命令、校验 stdout 会话令牌、原子读 JSON（遇写占用自动重试）、停止时优雅退出再杀进程树。 |
| `Services/AppSettings.cs` | **设置持久化**：记住上次工程目录、Python、窗口位置、是否显示内部窗口；存 `%APPDATA%\QScope\settings.json`，读写失败静默降级。 |
| `Views/ColorPickerDialog.cs` | **取色弹窗**：深色风格，40 个预设色板 + R/G/B 滑杆 + 实时预览；小白点色块即可，无需懂颜色编码。 |
| `Assets/QScope.png` / `QScope.ico` | 软件 Logo（根目录 `QScope.png` 生成）：ico 含 16/24/32/48/64/128/256 多尺寸，用于 exe、任务栏、标题栏及界面展示。 |

### 根目录

| 文件 | 作用 |
|---|---|
| `start.bat` | 一键启动：自动探测 dotnet、增量编译后运行；支持 `--no-build` / `--build`。保持纯 ASCII 以兼容 cmd。 |
| `QScope.png` | Logo 源图（玫红圆角方块 + 白色 QS，Q 内含十字准星）。 |
| `.gitignore` | Git 忽略规则（构建产物等）。 |

### 测试 `tests/`

| 文件 | 验证内容 |
|---|---|
| `e2e_injection.py` | 注入全链路冒烟：临时生成一个 demo PyQt 应用，验证启动、收树、拾取、SELECT、SET、各命令不报错。 |
| `smoke_windows.py` | 探针回归：自动弹多个对话框，验证全部窗口都能捕获。 |
| `test_set.py` | `SET` 实时改属性（几何/文本/颜色/字号等）单测。 |
| `test_richtext.py` | 富文本（HTML）序列化与处理单测。 |
| `test_custom_text.py` | 自绘/自定义控件文本适配器单测。 |
| `test_multiline_patch.py` | 多行隐式拼接字符串整块替换单测（直接测 AST 逻辑，不依赖 Qt）。 |
| `test_full_workflow.py` | 完整工作流：改文本/颜色/布局 → 生成补丁，验证改动条数与 skipped 噪声。 |
| `test_stretch.py` | 布局拉伸 `addWidget(..., stretch=N)` 回写单测。 |
| `test_geo_writeback.py` | 绝对定位控件 `move/resize` 回写单测。 |
| `HostSmoke/` | C# 端到端冒烟（`Program.cs` 直接链接主壳真实源码，启动注入、收树、发命令验证整条链路）。 |

---

## 四、探测能力与边界

| 项 | 情况 |
|---|---|
| 主窗口 / 独立悬浮窗 | 启动即抓 |
| 已创建但未显示的窗口/对话框 | 抓得到，标「隐藏」 |
| 运行中才打开的对话框、菜单、弹窗 | Show 事件 + 定时对账，**出现即自动入树** |
| 带 parent 的 QDialog | 作为独立顶层窗口列出并标「归属窗口」，不混进父窗口树 |
| 每个控件的源码位置 | 控件创建时抓栈，精确到工程内 file:line |
| Qt 内部窗口 | 保留并标 `internal`，默认隐藏，可勾选显示 |
| 从未实例化过的对话框类 | 运行时不存在，抓不到；**打开一次后即入树**（运行时探测的固有边界） |
| 动态 new 的控件 | 抓得到对象与属性；创建调用栈在工程内就有源码位置 |
| 布局定义与控件创建在**不同源文件** | 当前由 `addWidget` 反推的方案在同一文件内最可靠；跨文件会提示「无法自动回写」 |

### 可实时修改并回写的属性

- **文本**：普通文本直接改；自绘 Logo 等多行 HTML 也支持（整块替换）。
- **颜色**：前景 / 背景，点色块开取色器选取（底层改的是颜色编码，操作更简单）。
- **字体**：字号、加粗。
- **布局**：所属布局的内边距（左/上/右/下）、间距、控件拉伸比例。
- **富文本片段**：同一个 QLabel 内的不同文字片段可分别改颜色、字号、字体和粗体/斜体/下划线/删除线，仍保持一个控件和原有布局。
- **几何**：仅对**绝对定位**（不在布局里）的控件改 X/Y/宽高；布局管理的控件位置由布局分配，改边距/间距/拉伸即可。

> 说明：颜色/字号/加粗通过注入 `setStyleSheet` 的 CSS 生效（QSS 优先级高于
> `setPalette`/`setFont`）；源码里原本没有 `setStyleSheet` 时，回写会新增一行。

---

## 五、已验证结果

- 15 个 Python 回归脚本、注入 e2e 和 WPF 主壳构建已验证通过；测试脚本当前以独立进程运行，`pytest` 尚未接管这些顶层脚本。
- 回写增加同文件冲突检测、多文件预校验与失败回滚；临时会话文件按随机会话隔离。
- WPF 主壳构建 **0 警告 0 错误**。
- RepoPulse（PyQt6 / 110+ 控件）注入零报错，树选中行为明亮玫红整行，改文本/颜色/布局实时生效，
  【保存修改到源码】可正确生成差异并落盘。

## 六、后续可加（当前未做）

- 右键菜单 / Tooltip 弹出瞬间的快照保留。
- 目标进程已在运行时的附加模式（当前由工具负责启动）。
- 布局定义跨文件场景的回写增强。
- 非 UTF-8 源码的编码识别（已支持：UTF-8 含 BOM / GBK / GB18030 自动检测并按原编码写回）与 pytest 测试入口。
