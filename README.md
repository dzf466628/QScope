# QScope · PyQt UI 探测器

把 AI 写的 PyQt6 桌面程序**正常启动、独立运行**，在一旁实时列出它的
**所有窗口、所有 UI 元素**；点树或开拾取即可定位控件、看属性、跳到源码行。

- 壳：WPF / C# / .NET 8（深色主题，玫红主色）
- 探针：Python，零第三方依赖
- 测试工程：RepoPulse（PyQt6 / Qt 6.11 / Python 3.13）

---

## 一、使用步骤

1. 双击 `start.bat`（启动前自动增量编译 WPF 壳，保证运行的永远是最新代码）。
   - 参数：`start.bat --no-build` 跳过编译直接启动（秒开）；`start.bat --build` 强制重建。
   - 环境要求：构建需 **.NET 8 SDK**，运行需 **.NET 8 Desktop Runtime**（SDK 已内含）。
     缺失时脚本会提示：https://dotnet.microsoft.com/download/dotnet/8.0
   - dotnet 探测顺序：PATH → Program Files → Program Files (x86) → `%LOCALAPPDATA%\Microsoft\dotnet`；
     用户级安装（不写全局位置）也能识别，并会自动补 `DOTNET_ROOT`。
   - 双击一闪而过/程序起不来时，在 cmd 中手动运行 `start.bat` 查看报错；
     出现 `0x80008083` 或提示安装 runtime，即缺少 .NET 8 Desktop Runtime。
2. 点【选择工程文件夹】，选 PyQt 工程根目录（含 `main.py`）。
   - 自动识别工程内 `.venv` / `venv` / `env` 虚拟环境；没有则按注册表、常见安装目录、
     py launcher、PATH 顺序探测全局 Python，也可点【更改】手选。
3. 点【启动并注入】。
   - 工具会先结束同工程残留进程，再以**环境变量注入**方式启动目标程序，目标程序原生窗口照常出现。
4. 左侧树立即出现「主窗口 / 对话框 / 悬浮窗 / 菜单」等全部顶层窗口及其完整控件层级。
5. 在目标程序里正常操作：打开设置、添加项目、右键菜单……**新窗口一出现就自动进树**。
6. 两种定位方式：
   - 点左侧树节点 → 右侧看全部属性，目标窗口上画红框，并可【在 VSCode 中打开】源码行；
   - 点顶部【拾取控件】→ 到目标窗口点任意控件（点击被拦截，不触发业务）→ 自动选中树节点。
7. 顶部搜索框可按 objectName / 类名 / 文本过滤；勾选【显示 Qt 内部窗口】可看 Qt 自建的隐藏顶层窗口。
8. 【停止】结束目标程序；关闭工具窗口也会自动收尾。

---

## 二、零侵入原理（不改被测工程一个字）

```
QScope 启动子进程 python main.py
   环境变量：
     PYTHONPATH  = <工程根>\agent    （追加，不覆盖）
     QSCOPE_AGENT=1
     QSCOPE_WORKDIR=<工程根>
     QSCOPE_SESSION=<随机会话>
        │
        ▼
Python 启动的 site 阶段自动 import agent\sitecustomize.py
        │
        ▼
monkey-patch QWidget.__init__   → 每个控件诞生时抓调用栈，记录源码 file:line
monkey-patch QApplication.__init__ → App 就绪后挂载运行时：
        ├─ app.installEventFilter（全局，捕获所有窗口 Show/Hide/Close；激活态不入树）
        ├─ topLevelWidgets() 全量枚举 + 2 秒定时对账（双保险，防漏窗口）
        └─ stdin 命令线程（TREE / PICK_ON/OFF / SELECT / SET / CLEAR / QUIT）
```

- 被测工程目录里**不落任何文件、不改一行源码**；探针代码全部在 `QScope\agent`。
- 大数据走 `%TEMP%\QSCOPE_tree_<session>.json` 原子写；命令走 stdin，通知走 stdout，**无端口、无第三方包**。
- 进程结束后一切消失，仅 `%TEMP%` 留两份 JSON 快照。

---

## 三、探测能力与边界

| 项 | 情况 |
|---|---|
| 主窗口 / 独立 QWidget 悬浮窗 | 启动即抓 |
| 已创建但未显示的窗口/对话框 | 抓得到，标「隐藏」 |
| 运行中才打开的对话框、菜单、弹窗 | Show 事件 + 定时对账，**出现即自动入树** |
| 带 parent 的 QDialog | 作为独立顶层窗口列出，并标「归属窗口」，不会混进父窗口树 |
| 每个控件的源码位置 | QWidget 创建抓栈，RepoPulse 实测 **98/98 全部带 file:line** |
| Qt 内部窗口（菜单内部容器等） | 保留并标 `internal`，默认隐藏，可勾选显示 |
| 从未实例化过的对话框类 | 运行时不存在，抓不到；**打开一次后即入树**（这是运行时探测的固有边界） |
| 纯 Python 动态 new 的控件 | 抓得到运行时对象与属性；只要创建调用栈在工程内就有源码位置 |
| QAction（菜单/工具栏动作） | 菜单弹出后以 Qt 内部动作控件形式可见 |

属性面板含：窗口信息、类名/角色/objectName/文本、几何（相对+屏幕+sizeHint+sizePolicy）、
状态、字体、前景/背景色、布局 margin/spacing、QSS 原文、源码 file:line。

**实时改属性**：几何 X/Y/宽高、文本（含自绘 Logo 控件）、字号、前景/背景色可在属性面板
直接编辑，回车或失焦即通过 `SET` 命令实时生效并自动重抓（富文本 QLabel 为保护 HTML 只读）。

---

## 四、目录结构

```
QScope\
├─ start.bat                       一键启动（自动探测 dotnet、增量编译；--no-build/--build）
├─ README.md
├─ agent\                          注入到被测进程的 Python 探针（零依赖）
│   ├─ sitecustomize.py            Python 启动自动加载入口
│   └─ qscope_probe\
│       ├─ bootstrap.py            QWidget/QApplication 补丁 + 源码抓栈
│       ├─ runtime.py              多窗口发现 / 拾取 / stdin 命令 / overlay
│       └─ serializer.py           控件树序列化
├─ host\QScope.Host\              WPF 主壳（.NET 8）
│   ├─ MainWindow.xaml(.cs)        工具栏/控件树/属性面板/日志
│   ├─ Models\UiNode.cs            树节点模型
│   └─ Services\ProbeSession.cs    进程注入、协议解析、JSON 读写
└─ tests\
    ├─ e2e_injection.py           不依赖被测工程的注入全链路冒烟（临时生成 demo 应用）
    ├─ smoke_windows.py            探针回归：自动弹多个对话框验证全捕获
    ├─ test_richtext.py            富文本序列化单测（offscreen）
    ├─ test_set.py                 SET 实时改属性单测（offscreen）
    ├─ test_custom_text.py         自绘控件文本适配器单测
    └─ HostSmoke\                  C# 端到端冒烟（直接链接壳真实源码）
```

## 五、已验证结果（RepoPulse）

- 注入零报错，启动即抓 3 个真实顶层窗口（MainWindow、QMenu、FloatingStatusWidget）。
- 自动弹出 设置 / 添加项目 / 添加 Git 三个对话框后，窗口数 3 → 9、控件数 97 → 191，全部自动入树。
- 控件源码定位覆盖率 100%（98/98，精确到行）。
- Host 端到端冒烟 PASS：启动注入、收树、TREE、SELECT（红框+click 回传）、PICK_ON/OFF、停止全链路通过。

## 六、已做 / 后续可加（当前未做）

- ~~运行时改属性实时预览~~（已支持：几何/文本/字号/前景/背景色，回车或失焦生效）
- ~~一键回写源码（diff 确认）~~（已支持：面板里改完实时预览，点【写入源码改动】
  探针用 AST 定位构造行 / `setText` / `move/resize/setGeometry`，弹出 old→new 差异预览，
  确认【保存修改】才写文件；写前校验源码行未被外部改动；布局管理控件自动跳过几何回写）
- 右键菜单 / Tooltip 弹出瞬间的快照保留
- 进程已在运行时的附加模式（当前为工具负责启动）
- 字号 / 颜色自动回写（当前需源码里已有 setPointSize / setStyleSheet，否则列入"无法自动回写"）
