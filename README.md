<div align="center">

<img src="docs/images/QScope.png" width="96" alt="QScope">

# QScope · 桌面程序与网页的界面探测器

**看得见、改得动、能回写源码**

[![version](https://img.shields.io/badge/version-v1.4.1-EE335E?style=flat-square)](https://github.com/dzf466628/QScope/releases)
[![license](https://img.shields.io/badge/license-GPL--3.0-73df9a?style=flat-square)](LICENSE)
[![dotnet](https://img.shields.io/badge/.NET-8.0_WPF-512BD4?style=flat-square)]()
[![python](https://img.shields.io/badge/python-3.10%2B-ffc76b?style=flat-square)](https://www.python.org/)
[![windows](https://img.shields.io/badge/Windows-10%2F11-0078D6?style=flat-square)]()
[![mcp](https://img.shields.io/badge/MCP-server-8A2BE2?style=flat-square)]()
[![website](https://img.shields.io/badge/website-duadu.cc-ff879c?style=flat-square)](https://duadu.cc)

<sub>一个编程小白用AI捣鼓出来的工具，代码可能稀烂但真心好用 · 觉得有用点个 ⭐ Star</sub>

</div>

QScope 是一款界面探测器：把一个 PyQt 桌面程序**正常启动、独立运行**，在一旁实时列出它的
所有窗口、所有控件层级；点树或开拾取即可定位控件、看属性、改外观布局，并把改动**一键回写源码**。
同一个工具还支持**网页工程模式**（内嵌浏览器打开网页，探测 DOM、实时改样式，回写 HTML/CSS）、
**WPF 工程模式**（启动钩子注入 .NET 进程，回写 XAML）和**安卓模式**（真机界面树、回写 layout XML）。

还在用截图 + 肉眼对比界面？改个按钮文字要开 IDE、改代码、重新编译？打开 QScope，
**点一下控件，直接改，实时预览，确认后回写源码。**

---

## 核心能力

### 零侵入探测：不改被测工程一个字

把目标程序**正常启动、独立运行**，QScope 只在一旁看——被测工程目录里不落任何文件、
不改一行源码，探针代码全部在 QScope 自己的目录里。

- 运行中的全部窗口**出现即自动入树**：主窗口、对话框、悬浮窗、菜单、弹一下就关的浮层（快照形式保留）
- 控件创建时抓调用栈，每个控件都带**源码位置**（`file:line`，可在 VSCode 中直接打开）
- **四模式自动识别**：PyQt 工程 / 网页工程 / WPF 工程 / 安卓真机，选中目录即分型

四条链路的注入手段不同，但都是零侵入：PyQt 靠 `PYTHONPATH` 指向探针目录、WPF 靠
`DOTNET_STARTUP_HOOKS` 挂启动钩子、网页靠注入脚本、安卓靠系统的无障碍树——
**被测工程里都不落文件、不改源码**。

![工作区全景](docs/images/shot-workspace.png)

### 属性面板：看得见、改得动

点树节点或开拾取（Ctrl+P），右侧面板列出该控件全部属性，**改完立即在目标程序里生效**。

- 文本、颜色（取色器）、字号、加粗、布局边距/间距/拉伸，全部实时预览
- 富文本（HTML）控件：不同文字片段可分别改颜色、字号、字体、粗斜下划线，仍是同一个控件
- **可见性开关**：运行时隐藏/显示控件，保存回写 `setVisible(...)`（隐藏后在树里默认看不到，面板保持选中即可改回来）
- **窗口透明度**（仅顶层窗口）：0.00–1.00 实时调节，保存回写 `setWindowOpacity(...)`
- 改不了的属性（下拉框当前项、分组框标题等）明确标**只读**，不会让你改完才知道改不了

![属性面板](docs/images/shot-panel.png)

### 树里连"不是控件的东西"都看得见

菜单项（QAction）、表格行、列表项、下拉选项、页签文字、表头段——这些都不是 QWidget，
普通探测器里就是空壳。QScope 逐个枚举并标出来。

- 菜单项：文案 / 快捷键 / 是否禁用 / 是否勾选 / 分隔线，全都能看到
- 数据项：表格行（含单元格）、列表行、下拉选项（标出当前项）、页签（标出当前页）
- 状态位：图片是否破图、控件是否禁用、复选框是否勾选，一眼可辨

![控件树与数据项](docs/images/shot-tree.png)

### 改动回写源码：AST 定位 + 差异预览 + 备份回退

改完点【保存修改到源码】，探针用 **AST 解析源码**把运行时改动映射回对应行：

- 弹出「旧 → 新」差异预览，**确认才落盘**；写前校验源码没被外部改动，被改过就安全中止
- 落盘前原件自动备份，改动历史（时间 / 文件 / 逐条改动）可**一键回退**
- 回写结果用 `ast.parse` 校验，语法不合法直接拒绝写入，绝不会被改成跑不起来的样子

### MCP 接入：让 AI 直接读你的界面

内置 MCP（Model Context Protocol）服务端，Claude Desktop / Cursor 可以直接调用：

- `get_tree` / `get_node` / `get_meta`：读控件树与控件详情（只读，走快照文件）
- `set_property` / `save_patch`：改属性、触发回写（PyQt 模式）
- `android_grab` / `get_android_tree`：抓并读**安卓真机**的界面树（只读）
- 纯标准库实现，文件协议通信，不监听端口

![MCP 接入窗口](docs/images/shot-mcp.png)

### 安卓模式：真机界面也能看、能操作、能改回源码

手机插上就能用（或同一 Wi-Fi 下用「无线调试」配对，不必插线）：

- **看得见**：uiautomator 无障碍树 → 控件树 + 截图，点截图任意位置自动选中对应控件
- **找得到**：按文字 / resource-id / 类名过滤，保留命中控件的上级层级
- **改得动**：把控件映射回 `res/layout` 里的元素，改 `text` / `textSize` / `textColor` …
  保存即写回 XML，再一键「重新构建并安装」
- **能操作**：点击 / 长按 / 输入文本 / 按键 / 滑动 / 切深浅色，全部走真实触摸分发

边界（说清楚，免得白试）：

- 无障碍树**没有字号、颜色、padding**，所以属性只能在布局 XML 里改，不能运行时改；
  改完需要重新构建安装（十几秒起），不像 PyQt 那样立刻看到
- 代码里 `setTextSize()` 动态设的属性，改 XML 会被覆盖
- `adb input text` 只支持 ASCII，中文要么装 ADBKeyboard 要么在手机上自己输
- 少数厂商 ROM 会禁用 `uiautomator dump`

---

## 快速开始

### 下载安装包

前往 [软件官网](https://duadu.cc/app/qscope/index.html) 或
[GitHub Releases](https://github.com/dzf466628/QScope/releases) 获取最新版本。

```powershell
# 构建发布文件夹（含主壳 + 探针，拷到别的机器就能用）
git clone https://github.com/dzf466628/QScope.git
cd QScope
start.bat publish          # 输出到 dist\QScope
```

**目标机运行时依赖**：

| 依赖 | 何时需要 |
|---|---|
| .NET 8 Desktop Runtime | **不需要**——`start.bat publish` 产出的是**自包含**包（自带运行时，约 169MB；安装包约 50MB）。只有你自己用 `dotnet publish` 且不带 `-r win-x64 --self-contained` 时才需要 |
| Python + PyQt6 | 只探测 PyQt 工程时（**装在被测工程里**，不是装在 QScope 上） |
| WebView2 Runtime | 只用网页模式时（Win10/11 多数已内置） |

### 从源码运行

```powershell
git clone https://github.com/dzf466628/QScope.git
cd QScope
start.bat                  # 直接启动现有构建（不编译；首次或改代码后用 start.bat build）
start.bat build            # 先编译再启动
start.bat --no-build       # 等同默认，保留旧习惯
```

### 启用 MCP 服务器

1. 在 QScope 里打开工程并抓一次元素树（快照自动导出）
2. 「工具 → MCP 接入…」→ 点【复制配置】，加进 Claude Desktop / Cursor

窗口里给的那段配置是**按你机器上的实际安装位置生成的**（解释器 + `agent\mcp_server.py`
的绝对路径），直接粘就走，不用手改。下面只是样子：

```json
{
  "mcpServers": {
    "qscope": {
      "command": "python",
      "args": ["C:\\QScope\\agent\\mcp_server.py"]
    }
  }
}
```

服务端是 `agent/mcp_server.py`，纯 Python 标准库实现，零第三方依赖。

> 写回类工具（`set_property` / `save_patch` / `stop_app` …）走 `%TEMP%\qscope-mcp\commands`
> 的文件通道。命令必须带**本次会话的令牌**（随快照导出），否则主壳拒绝执行——
> 本机任何进程都能写那个目录，没有这道校验，别的东西丢个 JSON 进来就能停掉你正在跑的程序。
> 令牌挡不住能读 `tree.json` 的本机进程（文件协议的固有上限）；真正的安全边界是
> `save_patch` 的确认弹窗——写源码必须你手点一次。

---

## 四步上手

| 步骤 | 动作 | 说明 |
|------|------|------|
| **1** | 打开工程 | 选 PyQt 工程根（含 `main.py`）或网页工程目录（含 `index.html`），自动分型 |
| **2** | 启动注入 | 目标程序正常启动运行，树里立即出现全部窗口与控件；新窗口出现即自动入树 |
| **3** | 定位并修改 | 点树或开拾取（Ctrl+P）→ 右侧面板直接改，实时预览 |
| **4** | 保存回写 | 【保存修改到源码】→ 差异预览 → 确认落盘（自动备份，可回退） |

---

## 常见问题

<details>
<summary><b>我需要安装什么？</b></summary>

跑 QScope 自己**不需要额外装 .NET**：发布的包是自包含的（自带运行时）。从源码跑才需要
.NET 8 SDK。探测 PyQt 工程时，Python + PyQt6 装在**被测的那个
工程里**（QScope 会自动识别工程内的 venv，也可以手动指定）；网页模式需要 WebView2 Runtime，
Win10/11 多数已内置。

</details>

<details>
<summary><b>会不会弄坏我的工程？</b></summary>

探测阶段**零写入**：不改源码、不落文件。只有你在差异预览里点了【保存修改】才会写文件，
且写前有 `ast.parse` 校验（语法不合法拒绝写入）、原件自动备份、改动历史可回退。

</details>

<details>
<summary><b>改错了怎么撤？</b></summary>

两条路：①每次保存前的原件都备份在 `%APPDATA%\QScope\` 下，改动历史里可以一键回退到某次保存之前；
②QScope 还在运行时，Ctrl+Z 可以单步撤销界面上的改动（还没回写源码的）。
</details>

<details>
<summary><b>支持哪些技术栈？</b></summary>

PyQt6 桌面程序（注入式探测；PySide6 / PyQt5 暂不支持，探针只 import PyQt6）、静态网页工程（WebView2 探测）、
**React / Vue（2 / 3）前端工程**（dev server 模式，定位回写全套），以及
**Electron / Tauri**（渲染层即网页，内嵌 WebView2 直接接管，复用网页链路）、
**WinForms**（启动钩子注入 Control 树，实时改 Text/BackColor）、
**WinUI 3 / .NET MAUI**（进程外 UIA 探测：读树、实时改文本/勾选/滑块；源码回写需 XAML 映射层，暂不支持）。每类框架在
`demos/` 下有对应的最小测试工程。

</details>

<details>
<summary><b>为什么菜单项、表格行是只读的？</b></summary>

菜单项（QAction）和数据行不是控件、也不在你的源码里以可定位的写法存在——它们是运行时
动态对象。QScope 把它们完整展示出来，但写入需要在业务代码里调用 `addAction` / `setItem`，
这超出静态回写的安全边界，所以只读不写（诚实标注，不假装能改）。

</details>

<details>
<summary><b>数据存在哪？会动我的工程吗？</b></summary>

全部在 `%APPDATA%\QScope\`（工程记录、缩略图、备份、改动历史）。你的工程目录里
**不会有任何 QScope 的文件**。

</details>

---

<div align="center">

### 界面里每个功能都在菜单里

</div>

---

<!-- ============ 以下为技术文档 ============ -->

## 菜单栏与快捷键

| 菜单 | 里面有什么 |
|---|---|
| 工程 | 打开工程… / 按网址打开（dev server 只读）… / 返回工程库 |
| 运行 | 启动注入 / 停止 / 重新抓取元素树（F5） |
| 编辑 | 拾取元素（Ctrl+P） / 撤销上一条改动（Ctrl+Z） / 复制样式 / 粘贴样式 / 保存修改到源码… / 放弃未保存改动 |
| 视图 | 显示 Qt 内部件 / 显示隐藏元素（带勾选态） / 设计参考… |
| 工具 | 支持的架构… / MCP 接入… / 连接 Android 设备… / 保存后自动提交到 git（勾选态，默认关） |
| 帮助 | 检查更新 / 快捷键一览 / 关于 QScope |

菜单只做入口，逻辑全在原有按钮处理器里，且能用的项直接绑对应按钮的 `IsEnabled`——
这样"什么状态下能点什么"永远和真实能力一致，不会出现"菜单里能点、点了没反应"。
左侧图标栏仍然保留（高频操作），菜单是它的分类补充。

> **MCP 已可用（17 个工具，按已安装功能包裁剪）**：读取（get_tree / get_node / find_nodes / get_meta）、
> 截屏（screenshot，直接返回 PNG）、修改（set_property，仅 PyQt）、回写（save_patch）、
> 控制（undo / reload / start_app / stop_app / open_in_editor）、
> 设计参考（list_design_systems / get_design_system）、
> 安卓内置（android_grab / get_android_tree）、**安卓包自带**（android_tap，声明在 `mcp.json`）。
> 安卓包不在时，这三个工具一起从 tools/list 消失。
> 数据协议是文件：主壳每次抓树后导出快照到 `%TEMP%\qscope-mcp\tree.json`，服务端只读该文件，
> 不监听端口。把「工具 → MCP 接入」里的配置加进 Claude Desktop / Cursor 即可。

## 使用细节

### WPF 模式怎么用

菜单「工程 → 打开工程…」，选中含 `.csproj` 的目录即可——只要 csproj 里有
`<UseWPF>true</UseWPF>`，就自动认成 WPF 工程。分型优先级是 PyQt 40 > 网页 30 > WPF 20 > 安卓 10，
所以真遇到目录里既有 `main.py` 又有 csproj 的怪情况，按 PyQt 算。

**启动注入**：点「启动注入」，QScope 先找工程已编译出的 exe，找不到就**自动构建一次**
（构建失败会在日志里给出原因，不会静默）。然后以环境变量 `DOTNET_STARTUP_HOOKS`
挂上启动钩子——钩子在被测进程的 `Main` 之前执行，反射加载进程内探针。被测工程
**不改一行代码、不落任何文件**，探针 dll 全部在 QScope 的包目录里。

> WPF 模式**不需要 Python**，解释器栏会自动隐藏（`RequiresPythonRuntime = false`）。

**能看到**：窗口与控件树、类名/名称/文本、几何、源码位置（扫工程里的 `.xaml`，
按 `x:Name` 建索引）、选中与悬停高亮（与 Qt 统一：选中玫红、悬停蓝、1.5px 虚线）。

**能改**：文本 / 窗口标题 / ToolTip、前景色 / 背景色 / 悬浮态颜色、X/Y/宽高、
窗口透明度、控件透明度、可见性、启用禁用、字号 / 字体 / 粗体 / 斜体 / 下划线 / 删除线、
圆角、阴影（颜色 / 模糊 / 深度）、内边距、边框色与粗细、勾选态、值、最小/最大尺寸。

**能回写**：`XamlPatcher` 按起始标签做**文本级替换**（不用 XDocument 重写，避免注释、
空白与属性顺序被整文件重排），定位锚点优先 `x:Name`。

边界（先说清楚，免得白试）：

- **只回写直接写在 XAML 里、且有 `x:Name` 的元素**。代码里 `new` 出来或动态赋值的属性
  运行时能改，但没有可定位的 XAML 行，保存时会跳过并说明原因。
- **绑定属性会被本地值覆盖**：改一个由 `Binding` 驱动的属性时，日志会提示
  「原本由绑定驱动，已用本地值覆盖；保存源码后绑定仍在，重新运行会恢复绑定值」。
- `TextBlock` 没有 `Background`，运行时用一层 `Border` 包住它（不改 `x:Name`、树 id 不变）；
  回写是**结构性替换整段标签**，不是改一个属性值。
- 下划线 / 删除线只有 `TextBlock` 有 `TextDecorations`，给 `Button` 写会生成非法 XAML，
  所以面板对非 `TextBlock` 明确拒绝回写这两项。

### 安卓模式怎么用

菜单「工具 → 连接 Android 设备」。

**接线**（二选一）：

1. 手机开「开发者选项 → USB 调试」，插上，「刷新」即可看到设备
2. 手机和电脑连同一个 Wi-Fi，开「无线调试」→「使用配对码配对设备」，
   把弹窗里的 IP、配对端口、6 位码填进「手动填写」→「配对」

> 注意**配对端口 ≠ 连接端口**：手机页面顶部「IP 地址和端口」是连接端口，
> 点进「使用配对码配对设备」弹窗里的才是配对端口，且弹窗关掉即失效。
> 这是配对失败最常见的原因。

**看界面**：「抓取界面」读当前屏幕的控件树（只读，不需要给被测 App 加任何东西）。
点「截图」看画面，**点截图上的任意位置会自动选中对应控件**并画框。

**改属性**（要写回源码，需要工程目录）：

1. 展开「工程目录」→「浏览…」选中 Android 工程根目录 →「建索引」
   （索引把 `resource-id` 映射回 `res/layout` 里的元素，只读不写）
2. 树里选中控件 →「改属性…」→ 改值 →「保存到源码」
3. 「重新构建并安装」，十几秒后手机上就是新的

改完的每一条都会进「改动历史」（**本次运行内**有效，重启 QScope 后清空——
每次改动的原文件都已存到 `%TEMP%\QScope\android-backup\`，随时能找回）。
「撤销上一次」会把**那一条属性**改回去（不是整文件回滚——同一文件改过多个属性时，
整文件回滚会把后面的也抹掉）。

写回前有两道闸门：改完仍是合法 XML 才写；写盘前把原文件逐字节备份到
`%TEMP%\QScope\android-backup\`。

### 网页模式的内嵌浏览器

- **浏览器列宽度按窗口比例**（默认占「浏览器 + 属性面板」总宽的 45%），窗口拉宽时跟着长；
  拖分隔条会把这个比例重新记住，所以下次开窗口还是按比例铺开，不会退化成固定像素。
- **视口预设按宽度缩放**：选「手机 375 × 667」之类时，模拟出来的视口**宽度铺满预览区**，
  高度方向溢出靠滚动看（设备预览的通行做法）。所以预览区的宽度比例直接决定观感，
  这也是上面把浏览器列改成比例的原因。
- 预设走 CDP 设备模拟（`Emulation.setDeviceMetricsOverride`），
  页面里的 media query / `vw` / 响应式断点会真实响应，不是单纯把画面缩放。

**预览工具条**（浏览器列顶部）：

- **视口预设按钮组**：自适应 / 375 / 390 / 768 / 1024 / 1280 / 1920 一击直达，
  大于列宽时自动等比缩放整幅预览（CDP 设备模拟，media query / 响应式断点真实响应）
- **页面错误自动转发**：页面自己的 `console.error` / 未捕获异常 / 被拒绝的 Promise
  自动出现在日志面板（`[page] [console.error] …`），不用开 F12

**设计参考**（首页「设计参考」按钮 / 视图菜单）：随包 83 个产品的设计系统
（Apple / Stripe / Linear / Vercel / Figma 等，来自 VoltAgent/awesome-design-md，MIT，
固定 commit）。挑风格 → 点卡片 → 复制提示词：带 MCP 的版本让 AI 自己调
`get_design_system` 读规则再改；不带 MCP 的版本把主色/字体/关键约束内联进提示词，
任意 AI 都能直接照着改。

**自动更新**（帮助 → 检查更新；启动 3 秒后也会静默检查一次，设置可关）：
发现新版本会在下载窗里显示进度与速度，一键静默安装并自动重启新版。
更新源是自建 NAS 目录（`dudua.synology.me:8443/download/QScope/`），
发版流程：改仓库根的 `VERSION` 文件 → 跑 build_installer.ps1 →
把 `build\release\QScope_Setup_*.exe` 上传到 NAS 更新目录。

### 关于退出

关窗口和回工程库都要先收尾（停目标程序、卸内嵌浏览器、存工程状态）。这些动作
**在后台线程完成，界面不冻结**，状态栏会提示「正在停止目标程序… / 正在关闭内嵌浏览器…」；
有未保存改动时会先确认。实测（目标程序在跑）：停目标程序约 0.5 秒。
另外抓缩略图这类可能不返回的第三方调用都带了**时间上限**，超时就跳过，
不会把「回工程库」卡死。

### 提示与报错（全部是自绘弹窗）

界面里**没有系统弹窗**：提示 / 确认 / 报错全部是软件自己的深色圆角弹窗（色点区分信息、
警告、错误、询问）。有两点值得知道：

- **详情折叠**：技术细节（语法错误行号、WebView2 报错原文、异常堆栈）收在「显示详情」里，
  默认不吓人；需要复制时展开即可选中。
- **崩溃提示有限流**：万一某个操作触发未处理异常，程序不会退出（只坏掉当前这一下），
  提示里给出**日志路径**（`%APPDATA%\QScope\crash.log`）方便反馈；
  同一个异常 30 秒内最多弹一次，其余次数会合并成「另有 N 次同类错误」，不会连环刷屏。

### 复制 / 粘贴样式（把 A 的外观套到 B 上）

「编辑 → 复制样式」，选中另一个控件后「编辑 → 粘贴样式」。两种模式都支持，日志里会写明
复制了几项、来自哪个控件。

**只复制外观，不复制尺寸与边距**：把 A 的 40×24、8px 边距一起搬过去，那不是"样式像"，
那是把布局也搬了——多数时候是破坏而不是想要的效果。复制的是：文字色 / 背景色 / 背景图 /
字号 / 字体 / 粗细 / 斜体 / 下划线 / 对齐 / 圆角 / 边框（宽-线型-色）/ 透明度 / 层级 / 指针，
PyQt 侧另含悬浮态的底色与文字色。

粘贴走的是和手动改属性完全相同的通道，所以**照样能撤销、照样能「保存修改」写回源码**。
PyQt 侧一次下发（一条 `SETMANY`）只重抓一次树，粘十几项不会卡。

### 工程库（首页）

- **多工程**：不再只记一个 PyQt / 一个网页工程，数量不限；置顶的排前面
- **每个工程独立记住**：类型、自己的解释器（手动指定也保留）、窗口布局、
  「显示内部控件」开关、搜索词、展开的树节点
- **卡片封面**：打开工程时自动抓一张主窗口截图当缩略图
- **右键卡片**：置顶 / 在资源管理器中打开 / 从库中移除（**只删记录，不动文件**）
- **回首页前会拦一下**：目标程序里还有没保存到源码的改动时先确认，
  避免停掉进程把改动丢了
- 升级时自动把旧版 `settings.json` 里的工程目录迁成工程库记录

### 改动历史（像 git 一样）

每次【保存修改到源码】成功，都会记一条历史：

- 首页「最近改动」列出**时间 / 工程 / 改了哪些文件 / 几处改动 / 改动类型**
- 点一行打开详情：逐条列出**第几行、什么属性、旧值 → 新值**
- 详情窗里可以【回退到这次之前】—— 用这次改动前的备份把源码恢复回去

**回退的语义**（与 git 的 reset 类似，界面上会明确提示）：
该文件在这次保存**之后**的改动也会被一起覆盖，不只是手工修改，
也包括本工具后续几次保存。回退改的是磁盘源码，**如果目标程序正在运行，
需要重新点【启动注入】才能看到回退后的效果**。

> 每次保存前都会把原件备份到 `%APPDATA%\QScope\projects\<工程>\backup\`，
> 历史靠这份备份实现回退。所以清理备份时会**跳过所有仍被历史引用的**，
> 只清没人引用的旧份；历史本身保留最近 50 条。

数据全部在 `%APPDATA%\QScope\`（`projects\` 存工程记录、缩略图、各工程的备份与历史），
**不写进你的工程**。

> 同一时间只允许跑一个 QScope（第二个实例会把已有窗口顶到前台后退出），
> 避免两个进程互相覆盖工程记录。需要多开时设环境变量 `QSCOPE_ALLOW_MULTI=1`。

### 保存后自动提交到 git（默认关闭）

工程本身是 git 仓库、机器上又有 git 时，可以在「工具 → 保存后自动提交到 git」把它打开。
打开后每次保存回写成功，会为**本次改动的那些文件**追加一个 commit
（`QScope: 界面改动回写 (v1.1.0)`）。

分寸：

- **默认关闭**。往你的版本历史里写 commit 是"用户没要求就不该做"的动作，所以不替你做决定。
- 提交带 pathspec，**只动本次回写的那几个文件**——你暂存区里别的改动、工作区里正在写的
  业务代码都不会被顺手带走。
- 不是 git 仓库 / 找不到 git / 提交被钩子拦下：只写一行日志，**不影响保存结果**（文件已经写成功了）。
- 状态栏右侧会显示工程是否被识别为 git 仓库（`git ✓` / `git 仓库（未找到 git 命令）`）。
- 想指定 git 路径：`settings.json` 里的 `GitExe` 填完整路径，留空就用 PATH 里的。

---

## 网页工程模式

**同一个窗口、同一套界面，自动识别**：点【选择工程】选文件夹即可——含 `main.py` 进入 PyQt 注入模式；
含 `index.html` 等网页入口则自动切换为网页模式：**还是那棵树、那个属性面板、那排按钮**，
只是数据源换成 DOM，且**内嵌自有浏览器自动显示在窗口最右侧**。一次只能打开一个工程。

也可以用「工程 → 按网址打开…」直接填一个 `http://localhost:5173` 之类的地址：
树、属性面板、实时改、拾取全都照常。这条路是给 Vite / Next 这类"源码必须经 dev server 转译"
的工程留的——它们的源码用文件协议打开连样式和脚本都加载不出来。
填地址时**同时选上工程目录**就升级为「映射会话」：改动按 URL 路径对应到本地文件，
静态文件回写 HTML/CSS，React 工程回写 JSX（见下一节）；留空则保持只读。
按网址打开的会话不进工程库（端口常常是临时的）。

1. 入口自动探测 index / default / home / main.html；上次打开的工程目录会作为对话框初始位置。
2. 最右内嵌浏览器（WebView2 自有实例，独立数据目录，与用户 Edge 完全隔离）；
   运行时缺失时会给安装指引。页面内 `target=_blank` 弹窗一律被拦截，不会弹出外部窗口。
   目录与启动参数可覆盖：`QSCOPE_WEBVIEW_DATA`（绿色版把配置随身带）、
   `QSCOPE_WEBVIEW_ARGS`（远程桌面/虚拟机里 GPU 进程易崩，加 `--disable-gpu`）。
3. 属性面板可实时改：文本、文字/背景颜色、字号、字体、加粗斜体、宽高、外/内边距、
   圆角、**边框（宽/线型/颜色）、透明度、层级 z-index、鼠标指针、背景图（渐变 / url）、
   悬浮态（:hover 的文字与背景）**——**改完立即在页面生效**。
4. **状态位只读展示**（改不了，但一眼能看出来）：是否 `disabled`（点不动）、是否 `readonly`、
   `checkbox/radio` 是否勾选、输入框当前值（密码框只给掩码）、`select` 当前选中项、
   图片资源地址与**是否破图**（有 src 却解码不出尺寸，树上标「破图」）、`details` 是否展开。
   这些都不在 computed style 里，只能单独上报；PyQt 侧一直有 `enabled/value/checked`，两边现在对齐。
5. 文字写在子元素里也能看见：`<button><span>保存</span></button>` 这类写法直接文本节点是空的，
   树标题会回退取子元素文字；面板里标明「来自子元素，只读」——因为改的是直接文本节点，这段改不了。
5b. **Shadow DOM 与同源 iframe 也进树**（OPT-016）：open shadow root 的内容、同源 iframe 的
   内容都枚举为 host 的子节点，实时改 / 拾取定位 / 元素预览照常。路径用 ` >>> ` 标记文档边界
   （如 `body > my-card >>> h3`）。**这类内容不回写源码**——shadow 内容是脚本渲染的、
   源码里根本没有，iframe 内容在另一个文档里；保存时会明确列出跳过原因，页面上的实时效果保留。
   已知边界：closed shadow（JS 拿不到 root）、跨源 iframe（浏览器安全限制）、iframe 套 iframe
   的二级嵌套，都不枚举——是能力边界不是 bug。
5b2. **Tailwind / 工具类工程提示**（OPT-053）：改动元素的 class 疑似工具类时，保存预览
   会提示“以内联样式落盘，可能与构建产物叠加或脱节”——不阻断保存，知情即可。
6. 两种定位：点树节点 → 页面滚动定位并描边；点【拾取】→ 页面里点任意元素（点击被拦截）→ 自动选中树节点。
7. **保存回写**：点【保存修改】（带未保存计数）→ 弹出「旧 → 新」差异预览 → 确认后落盘。
   - **文本与内联样式**：定位 HTML 源码中对应元素，整块替换文本、合并或新增 `style` 属性；
   - **CSS 类样式**：当工程 CSS 中存在「唯一命中该元素」的规则时，直接写进 CSS 文件
     （改一个卡片不会误伤共享同类的其他元素）；无法唯一确定时自动回退为 HTML 内联 style；
   - 无法安全定位的改动会进入 skipped 提示列表（不静默写错）；写前校验源码未被外部改动，按原编码落盘。
   - **悬浮态（:hover）**：实时效果来自注入的 `<style id="qscope-hover">`；保存时写进
     CSS 文件的 `#id:hover` 规则（已有同选择器规则就合并声明，没有就紧跟基础规则追加）。
     **只有带 id 的元素会回写**——`tag.class:hover` 会波及共享类名的其他元素，
     与普通样式的安全边界一致；没有 id 的元素会明确提示"页面实时效果保留、不回写"。
   - **CSS 结构闸门**：落盘前校验括号配平与嵌套深度（扫描时跳过注释与字符串），
     规则块被切开就拒绝写入——CSS 没有 `ast.parse`，这道闸门是它的等价物。
     解析侧同样跳过注释/字符串里的 `}`，所以 `/* 旧值: } */`、`content: "}"` 不会把规则截断。
8. 边界：脚本动态生成的元素可在页面里实时改，但源码定位不到会明确提示；React/Vue 等框架工程
   页面里可实时改，源码定位不到会明确提示；页面刷新会把页面恢复为源码状态，未保存改动可选择保留或丢弃。
   **React 工程例外**：dev server 模式下元素可直接定位回 JSX 源码行（见下一节）。
   **Shadow DOM 与同源 iframe 里的内容能进树、能实时改，但不回写源码**（shadow 是脚本渲染的、
   源码里没有对应节点；iframe 内容在另一个文档里）。closed shadow（JS 拿不到 root）、跨源 iframe、
   iframe 套 iframe 的二级嵌套不枚举——这是能力边界，不是 bug。

### 内置框架与 demo 工程

Electron / Tauri / WinForms / WinUI 3 / MAUI 五个框架的识别、打开与测试 demo 在 `demos/`：

| demo | 验证内容 |
|---|---|
| `demos/electron-app` | package.json + main.js loadFile 入口解析 → 内嵌 WebView2 接管渲染层 |
| `demos/tauri-app` | src-tauri/tauri.conf.json 的 frontendDist 解析 → dist/index.html 接管 |
| `demos/winforms-app` | 启动钩子注入 → Control 树枚举 → 面板改 Text/BackColor 实时生效 |
| `demos/winui-app` | 可运行的 WinUI 3 示例程序（UIA 通道验证目标；独立 dotnet SDK 可构建，见 csproj 注释） |
| `demos/maui-app` | csproj 识别 fixture（MAUI 需 workload 才能构建示例，Windows 上与 WinUI 共用 UIA 通道） |

诚实边界：Electron 的主进程 / preload / nodeIntegration 逻辑不执行（QScope 渲染的是
静态层，依赖 IPC 的页面会缺功能）。WinForms 支持完整：实时修改生效 + Designer.cs 源码回写
（赋值行唯一命中才替换，运行时创建的控件诚实跳过）。

### 网页模式下 React / Vue 工程怎么用

React/Vite 与 Vue（2 / 3）工程的源码必须经 dev server 转译才能运行——用文件协议直接打开是坏页面。
正确姿势是**映射会话**（dev server 渲染 + 工程目录回写），两种进入方式：

1. **自动**：点【选择工程】选前端工程目录（`package.json` 里带 react 或 vue 依赖），
   QScope 自动探测本机 dev server（常见端口 5173/5174/3000/3001/4321/8080）——
   在跑就直接按映射会话打开；没在跑会弹窗提示先 `npm run dev`。
2. **手动**：自己起 dev server，然后「工程 → 按网址打开…」填地址（如 `http://localhost:5173`）
   并在「本地源码目录」里选工程根目录。

打开之后：

- **树和面板显示组件与源文件**：React 元素带「组件名 · 文件:行」（如 `App · App.jsx:28`），
  实现原理是 dev 模式下 React 自带的 owner stack + dev server 的 sourcemap 反解，
  **用户零配置**（React 18 及以下走 `_debugSource`，同样零配置）；
  Vue 元素带「组件名 · 组件文件」——Vue 没有官方的元素级源码注入，定位粒度是组件级，
  元素在模板内的位置由回写时的特征匹配补上（Vue 2 走元素上的 `__vue__` 属性，同口径）。
- **改了能回写源码**：文本、className/class、style 属性三类支持保存回写——React 写回
  JSX 源码（锚点行列精确），Vue 写回 SFC 的 `<template>`（模板内按标签+class+祖先链
  匹配，全文件唯一命中才写）。`{count}` / `{{ x }}` 表达式文本、动态 className、
  无 style 对象 / `:style` 绑定的样式改动会明确跳过并说明原因——绝不硬写。
- **样式改动的 CSS 回退**：内联不可写时（无 style 对象 / `:style` 绑定 / `:hover`），
  自动写进 CSS——React 写组件同目录的 CSS 文件（同名 css 优先），Vue 写 SFC 的
  `<style>` 块；合并仅限唯一命中的规则（同名规则多处出现即歧义 Skipped），
  Tailwind utility class 不写 CSS。
- **v-for 与歧义**：Vue 模板里同一身份出现多次（v-for 生成的重复元素）定位歧义，明确
  Skipped——宁可让用户手动改，不猜。
- **写前防线**：锚点/身份比对（结构漂移拒绝）→ 写前校验源码未被外部改动 →
  差异预览确认 → 落盘（React 侧另有 dev server 转译校验，写坏语法会告警，从改动历史回退）；
  每次保存前自动备份，改动历史可一键回退。
- **实时预览的边界**：框架拥有 DOM，组件重渲染时面板上的实时改动可能被还原——
  持久生效要保存回写（面板里也有说明）。
- **Tailwind 场景**：utility class 就是样式本身，改 class 字符串 = 改样式，回写走同一条通道。

边界：构建产物（dist 目录）没有 sourcemap 与 dev 字段，维持只读；动态内容明确 Skipped 不硬写。


---

## 整体架构与思路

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
| 主壳 → 探针（stdin） | `TREE` 立即重抓；`PICK_ON` / `PICK_OFF` 拾取开关；`SELECT:<id>` 选中；`SET:<id>:<属性>:<值>` 实时改；`SETMANY:<id>:<json>` 一次改多条（粘贴样式，只重抓一次树）；`PICKAT:<x>:<y>` 按屏幕坐标命中控件（与鼠标同一条命中逻辑，含薄元素吸附）；`SHOT:<id>:<路径>` 渲染控件 PNG；`SETSEG:<id>:<片段索引>:<属性>:<值>` 独立修改富文本片段；`PATCH:<id>` 生成单控件补丁（协议保留，宿主当前统一走 `PATCH_ALL`）；`PATCH_ALL` 汇总所有改动；`APPLY` 落盘；`CLEAR` 清高亮；`QUIT` 退出 |
| 探针 → 主壳（stdout） | `QSCOPE=ready/tree/click/patch/log session=<会话> ...` 短通知，主壳校验会话后再去读对应 JSON |
| `%TEMP%` JSON | `QSCOPE_tree_<会话>.json`（控件树）、`QSCOPE_click_<会话>.json`（选中节点）、`QSCOPE_patch_<会话>.json`（源码补丁），均为「先写临时文件再替换」的原子写；不同实例不会互相清理文件 |

### 诊断日志约定（`catch` 掉的异常分两类）

工具里到处是 `catch`：某个控件取不到字体、某次遥测发不出去，都不该让界面崩。但"兜住"和
"当没发生"是两件事，所以这里有一条硬规矩：

| 类型 | 判据 | 要求 |
|---|---|---|
| **降级** | 失败后用户看到的结果不变（缩略图没抓到、列宽没记住、遥测发不出去） | 可以静默，但 `catch` 后面**必须写清原因** |
| **用户可感知失败** | 失败会改变用户看到的结果（设置没存上、工程没进库、回写失败、命令轮询挂了） | 至少留一行记录；若是用户刚点的按钮，**必须当场告诉他** |

实现上分两层：服务层用 `AppLog.WarnOnce(tag, msg)`（写入 `%APPDATA%\QScope\crash.log`，
**同类只记一次**——这类失败常成串出现，每行都记会把日志刷成雪花）；
界面层用 `AppendLog`，失败就写在日志面板上，用户不用去翻文件。

已经按这条规矩处理过的：设置保存失败（开关重启后回退）、工程记录没进库（首页找不到它）、
MCP 快照导出 / 命令轮询失败、源码回写失败。其余 `catch` 都写明了原因；只有一类例外——
一行式清理（`try { x.Stop(); } catch { }`、`try { File.Delete(...); } catch { }`）不逐个注释，
原因就写在语句本身：清理失败不影响用户看到的结果。这类目前有 37 处
（`grep -c "catch { }" host sdk plugins`），都属「降级」而非「用户可感知失败」。

### 实时改 + 统一保存的设计思路

1. **先改、实时预览**：属性面板的每次编辑发一条 `SET`，探针立即在运行中的控件上生效
   （颜色/字号/加粗通过注入一段 `setStyleSheet` 的 CSS 实现，首次会备份原始 QSS），
   并把改动记进 `_user_changes`，然后重抓整树，界面马上反映新值。
2. **统一保存**：顶部一个【保存修改到源码】发 `PATCH_ALL`，探针把 `_user_changes` 里
   所有控件的改动，用 **AST 解析源码**定位到对应行，生成「旧 → 新」补丁，弹窗预览。
3. **确认才落盘**：点【保存修改】发 `APPLY`，探针按行倒序写文件，写前重新读盘校验，
   源码被外部动过就安全中止，不会覆盖你的新改动。

---

## 每个文件的作用

### 探针 `agent/`（注入到目标进程，零第三方依赖）

| 文件 | 作用与思路 |
|---|---|
| `sitecustomize.py` | **自动入口**。Python 启动的 site 阶段会自动 import 同名模块；仅当 `QSCOPE_AGENT=1` 才激活，把自身目录加入 `sys.path` 后调用 `bootstrap.install()`。任何异常都只打印、不影响目标程序启动。 |
| `qscope_probe/__init__.py` | 包标识与版本号。 |
| `qscope_probe/bootstrap.py` | **注入起点**。monkey-patch `QWidget.__init__`：控件诞生时用 `traceback.extract_stack()` 抓调用栈，定位到工程内源码的 `file:line`（存进 WeakKeyDictionary，控件销毁自动清）；patch `QApplication.__init__`：App 就绪后 new 一个 `ProbeRuntime` 并启动。 |
| `qscope_probe/runtime.py` | **运行时核心**。命令分发、多窗口发现与定时对账、`SELECT`/`SET`/`PATCH`/`PATCH_ALL`/`APPLY` 处理、实时改属性（几何/文本/颜色/字号/加粗/布局）、拾取（含 ≤3px 薄元素邻域吸附）、高亮 overlay、事件过滤器、stdin 线程与三个定时器。 |
| `qscope_probe/serializer.py` | **序列化**。把每个控件转成纯数据：类名/角色/objectName/文本（富文本另存并拆成 `richSegments`）、几何与屏幕坐标、可见/启用/选中状态、字体、最终生效的前景/背景色、QSS、自己管理的布局与父布局参数（边距/间距/拉伸）、源码位置；并枚举全部顶层窗口。另由 `menu_actions()` **单独枚举菜单项**：QAction 不是 QWidget、`child_widgets()` 看不到，不补这一层菜单在树里就是空壳（文案/快捷键/禁用/勾选/分隔线/子菜单入口都在这里上报，节点带 `isAction`）。同一层还有 `data_items()`：列表行 / 表格单元格 / 下拉选项 / 页签文字 / 表头段也都不是 QWidget，不补就是空壳（带 `isItem`，限量 + 截断说明）。 |
| `qscope_probe/source_patch.py` | **源码回写**。用 AST 把运行时改动映射回源码行：文本（含多行拼接整块替换）、绝对定位几何、颜色/字号/加粗（改/插 `setStyleSheet`）、布局（由 `布局.addWidget(控件)` 反推归属，改边距/间距/拉伸，缺语句则补行）。按字节处理中文列偏移，按行倒序落盘，写前校验；编码自动识别并保持（UTF-8 含 BOM / GBK / GB18030）。 |

### 主壳 `host/QScope.Host/`（WPF / .NET 8）

| 文件 | 作用与思路 |
|---|---|
| `QScope.Host.csproj` | 工程配置：net8.0-windows、启用 WPF、`ApplicationIcon` 指向 `Assets/QScope.ico`，并把 Logo 图片作为 Resource 打包。 |
| `App.xaml` | **全局视觉资源**：深色配色（深灰底 + 白字 + 玫红主色）、按钮（平滑悬停 + 按压缩放）、拾取开关、文本框、TreeView 及自绘 TreeViewItem 模板（展开三角 + 选中玫红整行）、动画勾选框、深色气泡、纤细滚动条、圆角分组框等样式。 |
| `App.xaml.cs` | **全局异常兜底**：UI 线程异常写 `%APPDATA%\QScope\crash.log` 并弹窗，避免程序无声崩溃。 |
| `MainWindow.xaml` | **主界面布局**：顶部菜单栏（工程 / 运行 / 编辑 / 视图 / 工具 / 帮助，首页也可见）+ 会话栏（选工程 / Python / 启动 / 停止 / 重抓 / 拾取 / 保存 / 内部窗口开关 / 状态点，只在工程内显示）、左侧控件树（含搜索框）、右侧属性检查器、底部日志。 |
| `MainWindow.xaml.cs` | **主界面逻辑**（约 2600 行，partial 拆分入口）：渲染控件树（保留展开/选中、虚拟化下延迟恢复选中）、模式切换、工程/Python 探测、提交 `SET`、设置还原与保存；其余按职责拆到四个 partial 文件（见下）。 |
| `MainWindow.Props.cs` | **属性检查器**：`RenderProps` 全家与编辑器工厂（文本框、数字框、颜色块+取色器、加粗勾选、边距/间距/拉伸、富文本编辑）。 |
| `MainWindow.Mcp.cs` | **MCP 反向通道**：会话令牌、树快照导出、命令轮询与全部工具实现（screenshot / find_nodes / save_patch / start / stop…）。 |
| `MainWindow.PatchPreview.cs` | **源码回写预览**：`PATCH_ALL` 差异弹窗、确认落盘、VS Code 打开定位；PyQt 模式撤销（Ctrl+Z）。 |
| `MainWindow.PythonLocator.cs` | **选择解释器**的界面动作（`OpenFileDialog` + 回填）；探测逻辑已迁到 `plugins/QScope.Arch.PyQt/PythonLocator.cs`。 |
| `sdk/QScope.Sdk/Models/UiNode.cs` | **数据模型（P2 起移入 SDK）**：`UiNode`（控件节点，含显示标题/图标等绑定字段）、`TreeSnapshot`、字体/布局/尺寸模型、`PatchEdit`（一条改动，含多行 `EndLine`）、`SourcePatch` 与多文件补丁 `MultiFilePatch`。宿主与功能包共用同一套类型。 |
| `plugins/QScope.Arch.PyQt/ProbeSession.cs` | **进程与会话管理**（P2 起在 PyQt 功能包里）：定位 agent 目录、按命令行匹配清理同工程残留进程、以环境变量注入启动目标程序、收发长度帧命令、校验 stdout 会话令牌、原子读 JSON（遇写占用自动重试）、停止时优雅退出再杀进程树。 |
| `Services/AppSettings.cs` | **设置持久化**：记住上次工程目录、Python、窗口位置、是否显示内部窗口；存 `%APPDATA%\QScope\settings.json`，读写失败静默降级。 |
| `Views/ColorPickerDialog.cs` | **取色弹窗**：深色风格，40 个预设色板 + R/G/B 滑杆 + 实时预览；小白点色块即可，无需懂颜色编码。 |
| `Views/UrlOpenDialog.cs` | **「按网址打开」输入窗**：只收 http/https，回车即开；并把"这是只读会话、不回写源码"写在窗口里，不让人事后才发现保存按钮点不亮。 |
| `Views/ThemedDialog.cs` | **全部提示/确认/报错弹窗**（替代系统 MessageBox）：代码构建的深色圆角窗，Info / Warn / Error / Question 四语义 + `Confirm` + 三态 `Ask`；详情折叠可复制、Esc 取消、回车走主按钮。**自绘失败只写日志，绝不回退系统框。** |
| `Services/AppLog.cs` | **落盘日志**（崩溃追溯）：`%APPDATA%\QScope\crash.log`，超 1MB 重写；写盘失败一律吞掉（记日志不能再抛）。 |
| `Services/CrashPopupThrottle.cs` | **崩溃弹窗限流**：纯时间逻辑，30 秒内最多一次，被压掉的次数在下次弹窗里合并说明；HostSmoke 直接喂时间戳验证。 |
| `Assets/QScope.png` / `QScope.ico` | 软件 Logo（根目录 `QScope.png` 生成）：ico 含 16/24/32/48/64/128/256 多尺寸，用于 exe、任务栏、标题栏及界面展示。 |

### 共享契约 `sdk/QScope.Sdk/`（P2 起，net8.0-windows）

| 文件 | 作用与思路 |
|---|---|
| `QScope.Sdk.csproj` | **契约程序集**：主壳与功能包共用同一套类型。宿主通过 ProjectReference 引用；功能包（P3 起）按 `apiVersion` 动态加载。 |
| `Contracts/ArchitectureContracts.cs` | **功能包契约**：`IArchitectureDescriptor`（清单 + 分型器）/ `IProbeEngineProvider` / `IWebEngineProvider` / `EngineUi` / `IProjectProbe` / `IHostServices` / `ArchitectureManifest`。引擎由能力接口提供，主壳只认接口。
| `Contracts/ArchitectureManifestReader.cs` | **清单读取与校验**：解析 `arch.json`，检查 id 合法性、apiVersion 是否等于主壳、入口程序集是否存在；安装与加载共用同一套规则。 |
| `Contracts/ArchitecturePackageScanner.cs` | **已安装包扫描**：遍历 `plugins/<id>/arch.json`，只发现与校验、不加载程序集；「支持的架构」窗口用它列磁盘包与不可用原因。 |
| `Models/UiNode.cs` | 控件/元素节点模型（原 `host/QScope.Host/Models/`）。 |
| `Models/ProjectRecord.cs` | 工程记录与它自己的界面状态（原 `Services/ProjectStore.cs` 顶部）；落盘仍由宿主的 `ProjectStore` 负责。 |
| `Models/AndroidUiNode.cs` | 安卓无障碍树节点（原 `Services/AndroidUiDump.cs` 顶部）；XML 解析仍留在宿主。 |
| `Models/ChangeRecords.cs` | 改动历史的数据模型（`ChangeEdit` / `ChangeFile` / `ChangeEntry`）；历史文件仍在宿主的 `ChangeHistory` 里读写。 |
| `HistoryPolicy.cs` | 历史/备份保留条数（50）的单一来源：宿主、网页写回与探针 `QSCOPE_HISTORY_KEEP` 都读它。 |
| `Services/EntryProbe.cs` / `TaskTimeout.cs` | 工程分型与异步超时上限；网页功能包也要用，故下沉。 |
| `Ui/ModalShell.cs` | **弹窗外壳**：标题栏 / 关闭键 / 主题色 / Section / Row / Divider。主壳与功能包共用，改一次配色全部生效。 |
| `Services/IProbeSession.cs` / `AgentLocator.cs` | **探针会话契约**与 agent 目录定位：主壳只依赖接口，PyQt 包提供实现（主壳不再静态引用该包）。 |
| `Contracts/IWebModeController.cs` | **网页模式契约**：`IWebModeController` + 只读节点视图 `IWebNode` / `IWebNodeStyle`。主壳只读 Tag/IdAttr/Style，完整 DOM 模型仍在功能包里。 |
| `Contracts/IAndroidWorkspace.cs` | **安卓门面**：连接状态、树、命中测试、点击、布局索引、截图、触摸拾取、MCP 快照、对话框入口；呈现仍留在主壳。 |
| `Services/PythonLocator.cs` | **解释器定位与自检**：venv → 注册表 → 常见目录 → py 启动器 → PATH；`ProbePyQtAsync` 提前 import 一次 PyQt6（结果按 exe 路径 + 修改时间缓存）。 |
| `Ui/PropInput.cs` | 字体目录、输入框属性键、对齐归一、数值步进：两种模式的属性面板共用。 |
| `Ui/DebouncedCommit.cs` | 「停顿即提交」绑定（300ms 防抖 + 回车 + 失焦兜底）。 |
| `Services/SourceTextFile.cs` | **源码编码识别与按原编码写回**：UTF-8(BOM) / UTF-16 / GB18030，认不出来就拒绝写。WPF 的 XAML 与 WinForms 的 Designer.cs 共用。 |
| `Services/ChangeHistoryWriter.cs` | **功能包侧备份 + 改动历史**：写 `history.jsonl` 与 `backup\<时间戳>-<guid>-<文件>`，格式与宿主 `ChangeHistory` 一致，历史面板可直接回退。 |
| `Profiling/ElementProfile.cs` / `UiNodeFacts.cs` | 元素分类与"节点 → 分类输入"的翻译，PyQt 与网页共用同一套词汇。 |

### 根目录

| 文件 | 作用 |
|---|---|
| `start.bat` | 一键启动：默认**直接启动现有构建**（不编译），`build` / `--build` 才先编译；`--no-build` 保留兼容。另支持 `test`（Python 回归）/ `e2e` / `wtest` / `smoke`（HostSmoke）/ `web-smoke` / `vp-smoke` / `ui-smoke` / `wpf-smoke`（WPF 两套）/ `accept-pyqt` / `accept-web` / `publish` / `build-all` / `open-tests` / `help`。保持纯 ASCII + CRLF 以兼容 cmd。 |
| `.github/workflows/ci.yml` | 提交闸门：`windows-latest` 上 `dotnet build -c Release -warnaserror` + `python tests/run_all.py` + `WebAcceptance demo-web`（软件渲染的 WebView2，不依赖可见桌面）。需要真实桌面会话的 HostSmoke / WebSmoke / UiSmoke / WpfSmoke / WpfHostSmoke 留在本地跑，理由写在文件头。 |
| `QScope.png` | Logo 源图（玫红圆角方块 + 白色 QS，Q 内含十字准星）。 |
| `.gitignore` | Git 忽略规则（构建产物等）。 |

### PyQt 模式 `plugins/QScope.Arch.PyQt/`（功能包服务层）

| 文件 | 作用与思路 |
|---|---|
| `ProbeSession.cs` | **进程与会话管理**：定位 agent 目录、按命令行匹配清理同工程残留进程、以环境变量注入启动目标程序、收发长度帧命令、校验 stdout 会话令牌、原子读 JSON（遇写占用自动重试）、停止时优雅退出再杀进程树。实现 SDK 的 `IProbeSession`（主壳不引用本程序集类型）。 |
| `ProbeCleanup.cs` | **残留进程判定**：命令行匹配（路径大小写不敏感）、"记录的 PID 是否还是同一个进程"（按启动时刻），供启动前清理与关窗收尾。 |

### WPF 模式 `plugins/QScope.Arch.Wpf/`（独立功能包）

> 与 PyQt 的「外部 Python 探针」不同，WPF 是**进程内探针**：钩子挂进目标进程后
> 反射加载探针 dll，靠 `%TEMP%\QSCOPE_wpf_*_<会话>.json` 与命令文件通信。
> 两个子项目单独构建，因为目标框架不同：

| 文件 | 作用与思路 |
|---|---|
| `WpfArchitecture.cs` | 包描述符：读嵌入的 `arch.json`，实现 `IProbeEngineProvider`；`RequiresPythonRuntime = false` 让主壳隐藏解释器栏。 |
| `WpfProjectProbe.cs` | 工程分型：目录里有带 `<UseWPF>true</UseWPF>` 的 csproj 才认领（`Priority = 20`，低于 PyQt 40、高于安卓 10）。`Entry` 存 csproj 文件名而不是易变的 bin 路径。 |
| `WpfProbeSession.cs` | **会话与进程**：解析 csproj → 找已编译 exe，找不到就自动构建 → 以 `DOTNET_STARTUP_HOOKS` + `QSCOPE_AGENT=1` 启动 → 命令文件/树文件/补丁文件/预览图/提示文件的全套收发；残留进程按 PID + 启动时刻清理。 |
| `XamlPatcher.cs` | **XAML 回写**：按起始标签做文本级替换（保留注释/空白/属性顺序），属性名映射见 `AttributeFor`；控制不了的属性返回 `null`，调用方记为 skipped 而不是硬写。 |
| `Probe/Installer.cs` | **进程内探针**（net6.0-windows，约 1.4k 行）：树枚举、`SET`/`GET`、拾取（`Adorner` 高亮，选中/悬停配色与 Qt 一致）、撤销栈（上限 50）、diff 累积、绑定覆盖提示。所有异常吞掉，绝不影响被测程序。 |
| `Hook/StartupHook.cs` | **启动钩子**（netstandard2.0）：全局命名空间下的 `StartupHook.Initialize()`，运行时按约定调用；只做环境变量校验 + 反射加载探针，失败静默。 |

### 网页模式 `plugins/QScope.Arch.Html/`（独立功能包）

> P2 收尾后，网页链路**全部代码都在功能包里**（含控制器、WebView2 桥与探测脚本）；
> 宿主只在 `MainWindow` 里 `new WebModeController(this, …)` 一处接触它，其余协作走
> `IHostServices`（树 / 属性面板 / 弹窗 / 历史 / MCP 快照）。删除该目录即删除整条链路。

| 文件 | 作用与思路 |
|---|---|
| `WebModeController.cs` | 网页模式控制器（非 UI）：**复用主窗口的控件树与属性面板**（仅切换数据源/模板），驱动最右一列内嵌浏览器；拾取/定位联动、实时改、统一保存；刷新/主窗关闭时对未保存改动弹窗确认。工具栏由 MainWindow 按模式路由。 |
| `plugins/QScope.Arch.Html/WebBridge.cs` | WebView2 生命周期与通信桥：独立数据目录、虚拟域名映射（免自建服务器）、探测脚本注入、运行时前置检测（缺失给安装指引）、浏览器进程崩溃上报、拦截外部弹窗。WebView2 托管依赖随功能包走。 |
| `plugins/QScope.Arch.Html/WebNode.cs` | DOM 节点模型（标签/id/class/几何/CSS 样式快照，与 probe.js 输出对齐）。 |
| `plugins/QScope.Arch.Html/WebTreeMerge.cs` | DOM 树增量合并渲染器（按 CSS 路径稳定键匹配，避免闪烁）。 |
| `plugins/QScope.Arch.Html/inject/probe.js` | 注入页面的探测脚本（**嵌入资源**，删包即删脚本）：DOM 枚举（SVG 子树折叠、节点数上限截断）、CSS 路径寻径、拾取高亮（overlay 不污染页面语义）、实时改（属性白名单 + px 单位补齐）。 |
| `plugins/QScope.Arch.Html/HtmlLocator.cs` | 轻量 HTML 定位器：源码解析 + 与 probe.js 同构的 CSS 路径定位，供回写用。 |
| `plugins/QScope.Arch.Html/CssPatcher.cs` | CSS 规则解析与选择器模拟命中：只有「唯一命中元素」的规则才允许写入（防误伤同类元素），通配/组合器/伪类选择器一律回退内联。 |
| `plugins/QScope.Arch.Html/WebPatcher.cs` | 回写器：按属性分流（内联已有→合并、CSS 唯一命中→写 CSS 文件、否则→新增内联）、差异预览、路径穿越防护、写前校验与原子落盘（编码保持）。 |
| `plugins/QScope.Arch.Html/WebPatchDialog.cs` | 网页源码回写差异预览窗（走 `IHostServices.ApplyWithHistory`：备份 → 写入 → 记历史由宿主统一做）。 |

> 同目录还有 `WebTreeFilter`（隐藏/搜索/类别过滤）、`UndoPlan`（撤销决策）、
> `ElementCapture`（元素预览截取计划）、`WebViewport`（视口缩放与设备模拟）、
> `PagePathMapper`（URL → 源文件）、`BrowserFailureThrottle`（故障日志节流），
> 都是可独立测试的纯逻辑。宿主 `host/QScope.Host/Web/` 目录已不存在。

### 网页演示工程 `demo-web/`

静态网页工程（index.html + style.css），用于体验网页模式：含内联样式、外链类样式、
重复卡片（验证多命中回退内联）、唯一 class 区块（验证 CSS 文件回写）。

### 测试 `tests/`

| 文件 | 验证内容 |
|---|---|
| `e2e_injection.py` | 注入全链路冒烟：临时生成 demo PyQt 应用，验证启动、收树、拾取、SELECT、SET、SETSEG、QUIT 与退出码。 |
| `smoke_windows.py` | 多窗口回归：自建 demo 工程并运行中弹出 3 个对话框，验证「出现即入树」、带 parent 的对话框作为独立顶层窗口 + 归属窗口信息、Qt 内部窗口标 internal、源码定位。**完全自包含，不依赖任何外部工程。** |
| `test_writeback_adversarial.py` | **回写对抗性测试**：不只看语法，而是用桩控件执行回写后的源码，验证「用户看到的改动」真的落地。覆盖同区间重叠、布局类型与 stretch、新增行顺序、编码保持、写前校验、兜底闸门等 20 个场景 / 50 项断言。 |
| `test_set.py` | `SET` 实时改属性（几何/文本/颜色/字号等）单测。 |
| `test_serializer_coverage.py` | **控件覆盖度回归**：文本取值适配（下拉/文本域/分组框/选项卡/状态栏/菜单栏）、角色 MRO 兜底（自定义子类不再 `Unknown`）、数据项枚举与限量、内部件标记、可写性标记。 |
| `test_richtext.py` | 富文本（HTML）序列化与处理单测。 |
| `test_custom_text.py` | 自绘/自定义控件文本适配器单测。 |
| `test_multiline_patch.py` | 多行隐式拼接字符串整块替换单测（直接测 AST 逻辑，不依赖 Qt）。 |
| `test_full_workflow.py` | 完整工作流：改文本/颜色/布局 → 生成补丁，验证改动条数与 skipped 噪声。 |
| `test_stretch.py` | 布局拉伸 `addWidget(..., stretch=N)` 回写单测。 |
| `test_geo_writeback.py` | 绝对定位控件 `move/resize` 回写单测。 |
| `HostSmoke/` | C# 端到端冒烟（`Program.cs` 直接链接主壳真实源码，启动注入、收树、发命令验证整条链路）。需要传入一个 PyQt 工程根目录，或设置 `QSCOPE_TEST_APP`；`QSCOPE_TEST_PYTHON` 可指定解释器。 |
| `WebSmoke/` | 网页模式端到端冒烟（WebView2 加载 demo-web，验证枚举/实时改/定位/HTML+CSS 回写/树合并/表单状态位）。断言针对 demo-web 的具体结构。 |
| `UiSmoke/` | **界面离屏冒烟**：不显示任何窗口，把 PyQt/网页属性面板的每条分支、9 种弹窗、主界面两种状态渲染成 PNG，同时断言 140 项关键事实（只读行没有变成输入框、数据组在、兜底段有内容才出现且能展开、焦点虚框已关…）。`start.bat ui-smoke`。它补的是单元测试证明不了的那一层：**面板到底长什么样**。 |
| `ViewportSmoke/` | **视口缩放冒烟**：真实 WebView2 + CDP 设备模拟，在若干预览区宽度下量真实几何，判据是「内容完整显示 ⟺ 可见 CSS 宽度 ≥ 页面布局宽度」（右边看不全就是这条不成立）。`start.bat vp-smoke`。 |
| `acceptance_pyqt_project.py` | **真实 PyQt 工程完整链路验收**：`python tests/acceptance_pyqt_project.py <工程根>`。阶段一只读跑真实工程（注入/收树/命令/实时改/性能）；阶段二在**工程副本**上做 PATCH_ALL + APPLY 落盘，并校验「只改了该改的文件、每处改动只动 1 行、结果仍可解析」。**绝不修改传入的真实工程。** |
| `WebAcceptance/` | **真实网页工程完整链路验收**（不依赖具体工程的通用版本）：`start.bat accept-web <工程根>`。加载 → 枚举 → 定位/拾取 → 实时改（文本/颜色/字号 + 白名单拒绝）→ 副本上回写并校验 HTML 标签守恒、CSS 大括号配平、脚本生成元素未被误写。 |
| `WpfSmoke/` | **WPF 包冒烟**：起 fixture 工程（`tests/fixtures/wpf_demo`）→ 启动钩子注入 → 收树 → 命名/未命名控件 → 属性改 → XAML 回写 → 备份。`start.bat wpf-smoke`。需要真实桌面会话。 |
| `WpfHostSmoke/` | **WPF 宿主链路冒烟**：不走包内 `WpfProbeSession`，而是走 `MainWindow` 的真实路径（切会话 / 收树 / 渲染 / 宿主协议改属性 / 缩略图 / 停止），覆盖 `WpfSmoke` 到不了的那一段。同样需要桌面会话，且**必须串行**。 |

---

## 探测能力与边界

> 本节表格以 **PyQt 模式**为例（它把「不是控件的东西」挖得最深）。网页模式的 DOM / Shadow DOM
> 见「网页工程模式」，WPF 模式的注入与回写边界见「WPF 模式怎么用」，安卓模式见上一节。

| 项 | 情况 |
|---|---|
| 主窗口 / 独立悬浮窗 | 启动即抓 |
| 已创建但未显示的窗口/对话框 | 抓得到，标「隐藏」 |
| 运行中才打开的对话框、菜单、弹窗 | Show 事件 + 定时对账，**出现即自动入树** |
| 带 parent 的 QDialog | 作为独立顶层窗口列出并标「归属窗口」，不混进父窗口树 |
| 每个控件的源码位置 | 控件创建时抓栈，精确到工程内 file:line |
| Qt 内部件 | 顶层窗口与子控件都保留并标 `internal`（滚动区容器 `qt_scrollarea_*`、分隔条手柄等），**默认隐藏**，可勾选【内部】显示 |
| 列表 / 表格 / 树 / 下拉 / 选项卡 / 表头的**数据项** | 抓得到：逐个列出**列表行、表格行（含单元格）、树节点、下拉选项（标出当前项）、页签文字（标出当前页）、表头段**。这些对象都不是 QWidget，属性面板是**只读**（写入在业务代码里，没有可定位的源码行）；数据量有上限（表格前 20 行 × 12 列、列表/树前 50 条），被截断时节点上会写明「共 N 项，仅显示前 M 项」 |
| 控件文本 | 不只认 `text()`：下拉取 `currentText`、文本域取 `toPlainText`、分组框 / 菜单 / 向导页取 `title`、选项卡取当前页签、状态栏取 `currentMessage`。有文字但改不了的（下拉、分组框、页签、状态栏）面板给**只读**文本行，不会让你改完才知道改不了 |
| 从未实例化过的对话框类 | 运行时不存在，抓不到；**打开一次后即入树**（运行时探测的固有边界） |
| 动态 new 的控件 | 抓得到对象与属性；创建调用栈在工程内就有源码位置 |
| 菜单 / 菜单栏里的项（QAction） | 抓得到：菜单节点下逐个列出**文案 / 快捷键 / 是否禁用 / 是否勾选 / 分隔线 / 是否有子菜单**。菜单项不是控件，属性面板是**只读**（改不了外观、无源码行可回写）；子菜单是独立 QMenu，在窗口列表里单独列出 |
| 弹一下就关的浮层（右键菜单 / Tooltip） | **关闭或销毁后仍留在树里**，以「快照」形式显示（最多保留最近 3 份，标题标「（快照）」，子项照旧可展开查看）。控件对象已不存在，所以不能改、也不显示预览图 |
| 工程自带 `sitecustomize.py` | **会被探针的同名入口遮蔽**：Python 只会 import 一个 `sitecustomize`，而探针目录排在 `PYTHONPATH` 最前。用 `sitecustomize` 做自己 bootstrap 的工程，那段逻辑在注入期间不会执行（去掉 `QSCOPE_AGENT` 环境变量即恢复） |
| 布局定义与控件创建在**不同源文件** | 当前由 `addWidget` 反推的方案在同一文件内最可靠；跨文件会提示「无法自动回写」 |

### 可实时修改并回写的属性（PyQt 模式）

- **文本**：普通文本直接改；自绘 Logo 等多行 HTML 也支持（整块替换）。
- **颜色**：前景 / 背景，点色块开取色器选取（底层改的是颜色编码，操作更简单）。
- **字体**：字号、加粗。
- **布局**：所属布局的内边距（左/上/右/下）、间距、控件拉伸比例。
- **富文本片段**：同一个 QLabel 内的不同文字片段可分别改颜色、字号、字体和粗体/斜体/下划线/删除线，仍保持一个控件和原有布局。
- **几何**：仅对**绝对定位**（不在布局里）的控件改 X/Y/宽高；布局管理的控件位置由布局分配，改边距/间距/拉伸即可。

> 说明：颜色/字号/加粗通过注入 `setStyleSheet` 的 CSS 生效（QSS 优先级高于
> `setPalette`/`setFont`）；源码里原本没有 `setStyleSheet` 时，回写会新增一行。

**WPF 模式**的属性清单与回写边界不同（多出圆角、阴影、边框、窗口透明度，但没有 QSS /
富文本分段），单独写在「使用细节 → WPF 模式怎么用」。**网页模式**的属性分组按元素类别
组织，见「网页工程模式」。

---

## 已验证结果

- **27 个 Python 回归脚本**（`tests/unit/test_*.py`，由 `run_all.py` 汇总）全部通过；注入 e2e、多窗口回归与 WPF 主壳构建同样通过。
  测试脚本当前以独立进程运行，`pytest` 尚未接管这些顶层脚本。
  > `run_all.py` 现在**同时看退出码和输出里的 `FAIL`**：此前有 4 个脚本只打印
  > `FAIL` 而没有 `raise SystemExit`，断言红了退出码仍是 0，汇总报「全过」。
  > 这条兜底让"新脚本忘了写退出码"也拦得住。
- 回写增加同文件冲突检测、多文件预校验与失败回滚；临时会话文件按随机会话隔离。
- **回写安全闸门**：落盘前用 `ast.parse` 校验回写结果，语法不合法就拒绝写入并报出行号
  （避免「列偏移算错 / 多条编辑叠加」把用户工程改成跑不起来的样子）；
  同一区间只允许一条编辑，另有去重兜底。
- WPF 主壳构建 **0 警告 0 错误**。
- RepoPulse（PyQt6 / 110+ 控件）注入零报错，树选中行为明亮玫红整行，改文本/颜色/布局实时生效，
  【保存修改到源码】可正确生成差异并落盘。
- 网页模式 WebSmoke：demo-web 全链路（枚举/实时改/定位/HTML 回写/CSS 文件唯一命中回写/多命中回退内联/写前校验）断言通过。
- 两类冒烟需要外部输入，属可选回归：`smoke`（HostSmoke）需传入 PyQt 工程根，`web-smoke`（WebSmoke）需 WebView2 运行时。
- **2026-10-27 实测基线**（数字是跑出来的，不是估的；当日收尾全量验收的实测值）：
  Python 回归 **23/23**（新增 `test_visibility_opacity.py`：可见性/透明度回写的插入、替换、
  不叠加行、小数保真）；注入 e2e **PASS**（含 `SHOT` 截图、`SETMANY` 批量、`PICKAT` 薄元素
  拾取、`SET visible`/`SET windowOpacity` 回显断言）；
  `HostSmoke`（夹具工程 `tests\fixtures\pyqt_demo`）**122 项 PASS**（+6：全局解释器防误杀 1、
  git 只提交清单内文件 2、CSS 注释/字符串里的 `}` 3）；
  `WebSmoke`（demo-web + WebView2）**206 项 PASS**（累计 +46：外观/层叠四项实时改 7、
  属性回写 1、背景图 2、按网址打开的只读会话 3、悬浮态 :hover 7、网页侧类别过滤 2、
  **Shadow DOM / 同源 iframe 7**、跨文档 hover 拒绝 1、悬浮态重放前提 3、类别图标 1、路径映射与防穿越 6、Tailwind 检测与警告 4、页面错误转发 2）；
  `UiSmoke`（离屏渲染 38 张截图）**77 项 PASS**；
  `smoke_windows`（多窗口 + 浮层快照）**PASS**；
  `dotnet build QScope.sln`（Debug / Release）**0 警告 0 错误**。
  > 这一轮把"0 警告"重新做实了，并落成了 CI 规则（`.github/workflows/ci.yml` 用
  > `-warnaserror` 构建 + 跑 `run_all`）：上一版 README 写 0 警告时，`GitIntegration`
  > 有不可达代码和一个从不使用的字段、`Telemetry` 有一个从不赋值的测试注入口，实际是 6 个警告。
- **2026-10-26 基线（历史对照）**：Python 回归 **22/22**（新增 `test_serializer_coverage.py`，41 项断言）；
  `HostSmoke` **108 项 PASS**（+5：内部子控件 2、数据项 3）；
  `WebSmoke`（demo-web + WebView2）**160 项 PASS**（+10：表单状态位与嵌套文字）；
  `ViewportSmoke`（真实 WebView2 + CDP）**PASS**；
  `UiSmoke`（离屏渲染 38 张截图）**75 项 PASS**。
- **2026-10-20 基线（历史对照）**：Python 回归 **21/21**；`HostSmoke` **103 项 PASS**；
  `WebSmoke` **150 项 PASS**；`WebAcceptance`（demo-web 副本）**PASS**（3 处改动 / 1 文件，
  CSS 分流到 style.css，HTML 标签数守恒、大括号配平）；`smoke_windows` **PASS**（含菜单项与浮层快照）；
  `dotnet build QScope.sln` **0 警告 0 错误**。
  改动其中任何一条断言/规则后，请按这几个数字重新对齐，别让基线悄悄漂。

### 真实工程验收结果

在真实工程上跑完整链路（`accept-pyqt` / `accept-web`），**验收过程不修改被测工程**（回写在副本上完成，事后核对过文件哈希与 mtime）：

| 工程 | 规模 | 关键结果 |
|---|---|---|
| SpriteSheetTool（PyQt6 / Qt 6.11） | 204 控件 / 6 窗口 | 启动到 ready **0.5s**；源码定位覆盖率 **81%**；单次 dump **0.13s**；SET 文本/颜色/字号全部生效；PATCH_ALL 4 处改动跨 **4 个源文件**、零 skipped、零冲突；APPLY 后每个文件**恰好改动 1 行**、行数不变、全部仍可解析 |
| ai（单文件网页 SPA / 2165 行） | 215 DOM 节点 | 枚举无截断；定位/拾取/overlay 正常；实时改文本/颜色/字号生效，白名单外属性被拒；源码可定位 **191/215**（24 个为脚本生成，回写正确跳过）；回写后 HTML 标签数守恒、脚本生成元素未被误写 |

### 回写的已知边界（不保证自动处理）

- **只保证生成可解析的源码，不保证运行时等价**：回写改动一律先经差异预览，需人工确认。
- 回写会改写源码文本，但**不会执行**它；语义等价性由用户通过预览判断。
- `stretch` 仅在盒式布局（QHBoxLayout / QVBoxLayout / QBoxLayout）下回写，
  网格/堆叠布局会跳过并提示（这些布局的 `addWidget` 不接受 stretch，硬写会 TypeError）。
- 源码被外部编辑器改动后会拒绝写入（写前逐行校验），需重新点「保存修改」生成补丁。
- 编码回退到 latin-1 的文件（既不是 UTF-8 也不是 GB18030）里写入非 ASCII 字符会退化为 `?`。
- 布局定义与控件创建跨文件时，由 `addWidget` 反推的方案可能失败并提示手动处理。

## 后续可加（当前未做）

> 长期待办统一维护在 **[docs/optimization-backlog.md](docs/optimization-backlog.md)**（编号制，
> 只增不改，含动机 / 方案 / 验收 / 待定问题）。下面这份是历史遗留的简述，新增条目请写进清单。

- 菜单项 / 数据项只读：不支持改菜单文案、启用状态，也不支持改列表行 / 表格单元格 / 页签文字
  （要支持得先做 `addAction(...)` / `setItem(...)` 的 AST 回写，见 OPT-012）。
- 布局定义跨文件场景的回写增强。
- 同一行多条语句的控件分别改动时，当前按「冲突」整体拒绝保存（可优化为按列合并）。
- 目标机缺 WebView2 / .NET 时的自检前置提示（当前是打开工程时才报错）。
- pytest 测试入口（当前 27 个回归脚本为独立进程运行；源码编码识别已支持 UTF-8 含 BOM / GBK / GB18030 自动检测并按原编码写回）。

---

## 打包与分发

```bat
start.bat publish                 :: 输出到 dist\QScope
start.bat publish D:\some\where   :: 或指定目录
```

这一条会做两件事，缺一不可：

1. `dotnet publish -c Release` 产出 `QScope.exe` 与依赖；
2. **把 `agent\` 探针目录复制到输出目录旁边**，并清掉 `__pycache__`。

> 为什么必须第 2 步：主壳靠 `ProbeSession.LocateAgentDir()` 从 exe 所在目录**向上最多 7 层**
> 找 `agent\sitecustomize.py`。单独跑一次 `dotnet publish` 得到的目录里没有 `agent\`，
> 拷到别的机器上 PyQt 模式会直接报「agent 探针目录缺失」——探针根本没带过去。

### 功能包（架构包）打包

> 扩展点（端口）清单、清单字段、新增一个架构的检查表：见 **`docs/architecture-extension-points.md`**。
> 分块职责、关键流程、改哪一块、下次优化的入口：见 **`docs/module-map.md`**。

```powershell
powershell -ExecutionPolicy Bypass -File build\pack-arch.ps1 -Arch html
powershell -ExecutionPolicy Bypass -File build\pack-arch.ps1 -Arch pyqt
```

产出 `dist\qscope.arch.<id>-<version>.qs`（本质是 zip）与同名 `.sha256`。包根目录直接是 `arch.json` +
入口程序集 + 依赖，没有多余一层文件夹。两条规则：
1. **`QScope.Sdk.dll` 不打进包**：清单里声明 `{ "id": "qscope.sdk", "mode": "shell" }`，
   打包脚本会把它删掉——SDK 由主壳提供，两份会让契约类型出现两个身份（`is` 判断失败）。
2. 打包前校验清单里的入口程序集确实存在，缺了直接失败，不产出坏包。

每个功能包目录下有自己的 `arch.json`（id / name / version / apiVersion / minShellVersion /
assembly / badge / dependencies）；版本号与主壳 `VERSION` 是两套，功能包可以独立发版。

**开发态不用打包**：构建后宿主输出目录下就有 `plugins\<id>\`（由 `build/ArchPacks.targets`
生成，结构与 zip 解压后一致），「工具 → 支持的架构…」里能直接看到。

**安装 / 更新**：窗口按「一行两张卡片」展示功能包，安装、更新、卸载都在卡片上完成。
「刷新」会读 NAS 的 `packs/` 目录页（`https://dudua.synology.me:8443/download/QScope/packs/`，
与软件更新同一个下载根），按文件名 `qscope.arch.<id>-<版本>.qs` 识别，卡片上显示
「安装 / 更新 x.y.z / 已是最新」。不再提供本地文件选择入口；也不校验哈希
（HTTPS + 安装时的清单校验是当前边界）。装卸后需重启 QScope 才创建引擎。

**卸载**：程序集被当前进程加载时无法直接删除，卸载会写入 `.disabled` 标记并立即从列表消失，
下次启动时清理目录。

**目标机需要**（这些是运行时依赖，与 QScope 自身无关）：

| 依赖 | 何时需要 | 说明 |
|---|---|---|
| .NET 8 Desktop Runtime | **不需要** | 发布包自包含（`start.bat publish` 带 `-r win-x64 --self-contained`）；仅当自行用框架依赖方式发布时才需安装 |
| WebView2 Runtime | 只用网页模式时 | Win10/11 多数已内置；缺失时打开网页工程会给出安装指引 |
| Python + PyQt6 | 只用 PyQt 模式时 | **装在你要探测的那个工程里**，不是装在 QScope 上 |

版本号只有一个来源：仓库根的 **`VERSION`** 文件（形如 `1.3.12`，必须是纯数字三段）。
主壳的 csproj 在构建时读它、探针和 MCP 服务端在运行时读它，所以标题栏、MCP 握手、
探针上报看到的是同一个数字——改版本只改这一个文件。`tests/test_version_consistency.py`
会拦住"又写死一处"的退化。

---

<div align="center">

**[duadu.cc](https://duadu.cc)** · 软件官网：[QScope](https://duadu.cc/app/qscope/index.html) · [GitHub](https://github.com/dzf466628/QScope)

如果这个工具对你有帮助，点个 ⭐ **Star** 支持一下吧！
邮箱 3140992714@qq.com · 微信 vime1230 · 欢迎聊天交流

本软件以 **GNU GPL v3** 开源，可自由使用、修改与再分发。改了啥好玩的欢迎告诉我一声。



</div>

---

## 遥测说明

> 做遥测就俩原因：看看有没有人用，顺便看看哪个功能该砍。有人用我就挺开心的。有bug或者想聊天，邮箱甩过来。

本软件包含匿名使用统计上报，用于了解功能使用情况以改进产品。

**上报时机：** 启动一次、退出一次；运行期间**每 15 分钟**一次心跳（只为判断会话是否还活着）。

**上报内容（均已脱敏）：**
- 软件版本号
- 功能使用计数（仅功能名 + 次数，不含文件名、路径、控件文本）
- 脱敏机器标识（MAC + 卷序列号经 SHA256 哈希取前 16 位，不可逆）
- 本机 IP 前三段（如 `192.168.0.*`）
- 计算机名脱敏（保留前 5 位，如 `DESKT***`）

**不上报：** 任何用户文件、路径、素材内容、控件文本、个人身份信息。

**关闭方式：** 设置环境变量 `HTSJ_DISABLE=1` 即可完全关闭遥测。
