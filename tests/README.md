# 测试工程总览

所有测试集中在本目录，按「跑法」分三层：

```
tests/
├── smoke/          冒烟：需要桌面，验证链路能跑通
│   ├── HostSmoke/      PyQt 全链路 353 条 + 功能包缺失降级 10 条 + 安装/版本/多工程并存
│   ├── WebSmoke/       WebBridge 210 条（DOM / Shadow / iframe / 实时改 / CSS）
│   ├── ViewportSmoke/  视口缩放与设备模拟
│   ├── UiSmoke/        界面断言 140 项（不动键鼠、不写注册表）
│   ├── WpfSmoke/       WPF 深度冒烟 79 项（wpf_demo 专用）
│   ├── WpfHostSmoke/   WPF 宿主路径 35 项（wpf_demo 专用）
│   └── smoke_windows.py
├── acceptance/     验收：拿真实工程跑完整链路
│   ├── WebAcceptance/      网页验收（传目录；对 web_app 出 97 节点 / 80 可定位）
│   ├── WpfAcceptance/      WPF 通用验收 9 项（对任意工程成立）
│   ├── acceptance_pyqt_project.py <工程目录>
│   ├── e2e_injection.py
│   └── test_full_workflow.py
├── unit/           纯逻辑：不需要桌面，一键回归
│   ├── run_all.py          27 个脚本并行 4 路，约 14 秒
│   └── test_*.py
├── fixtures/       夹具（被探测的目标，不是测试本身）
└── QScope.Tests.sln
```

## 夹具：两套并存，各管一段

| 夹具 | 定位 | 规模 |
|---|---|---|
| `fixtures/pyqt_demo` | **控件类型覆盖**：单文件，尽可能多摆控件 | 1 文件 / 161 行 |
| `fixtures/pyqt_app` | **真实工程结构**：main + theme + ui 分层，含菜单/工具栏/状态栏、自定义控件、对话框、运行时动态增删 | 5 文件 / 520 行 / 123 控件 |
| `fixtures/wpf_demo` | WPF 控件类型覆盖 | 7 文件 / 98 行 |
| `fixtures/wpf_app` | 真实 WPF：资源字典 + 自定义 UserControl + 多窗口 + DataGrid | 9 文件 / 380 行 |
| `fixtures/web_app` | 真实网页：多页面 + 外部 CSS/JS + Shadow DOM + 同源 iframe + 脚本生成节点 | 4 文件 / 97 节点 |

**为什么不能只留一套**：单文件夹具测「每种控件读不读得动」；多文件夹具测「跨文件定位、
跨文件回写、模块内自定义控件、脚本生成节点要跳过」。`pyqt_app` 第一次跑验收时，
实时改目标来自 **2 个源文件**——这是单文件夹具永远覆盖不到的。

## 常用命令

```powershell
# 纯逻辑回归（不需要桌面，CI 只跑这个）
python tests\unit\run_all.py

# PyQt 全链路（需要桌面 + PyQt6 解释器）
tests\smoke\HostSmoke\bin\Debug\net8.0-windows\HostSmoke.exe tests\fixtures\pyqt_demo

# 网页验收：内置 demo-web 或任意工程目录
tests\acceptance\WebAcceptance\bin\Debug\net8.0-windows\WebAcceptance.exe demo-web
tests\acceptance\WebAcceptance\bin\Debug\net8.0-windows\WebAcceptance.exe tests\fixtures\web_app

# WPF：深度冒烟针对 wpf_demo，通用验收可跑任意工程
tests\smoke\WpfSmoke\bin\Debug\net8.0-windows\WpfSmoke.exe
tests\acceptance\WpfAcceptance\bin\Debug\net8.0-windows\WpfAcceptance.exe tests\fixtures\wpf_app

# 只构建测试
dotnet build tests\QScope.Tests.sln -c Debug
```

## 约定

- 需要桌面的测试**不进 CI**，也不进 `run_all.py`。
- 临时目录一律固定名 + 运行前清空（WebView2 数据目录约 5MB/次，曾累积到 1.2GB）。
- 等待异步结果用**轮询到期望状态**，不要用固定 `sleep`（曾造成两处 flaky）。
- 新增测试放对层：纯逻辑进 `unit/`、要桌面的进 `smoke/`、验证真实工程的进 `acceptance/`。
- 断言尽量与夹具解耦（别写死控件名、节点数上限）；确需绑定的，在注释里写明"某某专用"。
