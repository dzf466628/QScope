# 测试工程总览

所有测试集中在本目录。根目录 `start.bat` 与 CI 都从这里取入口，新增测试请同时更新本文件。

## 两条夹具线

| 夹具 | 定位 | 规模 |
|---|---|---|
| `fixtures/pyqt_demo` | **控件类型覆盖**：单文件，尽可能多地把 PyQt 控件摆进去 | 1 文件 / 161 行 / 63 控件 |
| `fixtures/pyqt_app` | **真实工程结构**：多文件模块化（main / ui / theme），含菜单栏、工具栏、状态栏、自定义控件、对话框、运行时动态增删 | 5 文件 / 约 520 行 / 123 控件 |
| `fixtures/wpf_demo` | WPF 控件类型覆盖 | 7 文件 / 98 行 |
| `fixtures/wpf_app` | 真实 WPF 结构：资源字典 + 自定义 UserControl + 多窗口 + DataGrid | 9 文件 / 约 380 行 |
| `fixtures/web_app` | 真实网页结构：多页面 + 外部 CSS/JS + Shadow DOM + 同源 iframe + 脚本生成节点 | 4 文件 / 97 节点 |

**为什么要两套**：单文件夹具测的是「每种控件能不能读、能不能改」；多文件夹具测的是
「跨文件定位、跨文件回写、模块内自定义控件、脚本生成节点要跳过」。两者不能互相替代——
`pyqt_app` 第一次跑验收时，实时改目标来自 **2 个源文件**，这是单文件夹具永远覆盖不到的。

## 测试项目

| 项目 | 类型 | 需要桌面 | 覆盖 |
|---|---|---|---|
| `HostSmoke` | 控制台 | 是 | PyQt 全链路 353 条 + 功能包缺失降级 10 条 + 安装/卸载/版本/两种工程并存 |
| `WebSmoke` | 控制台 | 是 | WebBridge 210 条：DOM/Shadow/iframe/实时改/CSS/Profile 清理 |
| `ViewportSmoke` | 控制台 | 是 | 视口缩放与设备模拟 |
| `WebAcceptance` | 控制台 | 是 | 真实网页工程验收（传目录参数；对 web_app 跑出 97 节点 / 80 可定位） |
| `WpfSmoke` | 控制台 | 是 | **wpf_demo 专用**深度冒烟 79 项（写死 TxtTitle/BtnPrimary 等，换工程会失败） |
| `WpfHostSmoke` | 控制台 | 是 | **wpf_demo 专用**宿主路径 35 项 |
| `WpfAcceptance` | 控制台 | 是 | **通用** WPF 验收 9 项，对任意 WPF 工程成立（复杂度/命名密度/源码定位/改属性回显） |
| `UiSmoke` | 控制台 | 是 | 界面断言 140 项（不用键盘鼠标，不写注册表） |

`WpfSmoke` / `WpfHostSmoke` 与 `WpfAcceptance` 的分工：前两者测「探针覆盖了哪些控件类型」，
必须绑定已知夹具；后者测「接入任意真实工程的能力」，只断言与工程无关的性质。

## Python 脚本

`run_all.py` 是回归入口，跑 28 个纯逻辑脚本（不需要桌面），并行 4 路，约 14 秒：

```powershell
python tests\run_all.py
```

其余脚本按需手动跑，多数需要 PyQt 环境或桌面：

| 脚本 | 说明 |
|---|---|
| `acceptance_pyqt_project.py <工程目录>` | PyQt 工程验收（33 项），支持任意工程目录 |
| `e2e_injection.py` | 注入链路端到端 |
| `test_full_workflow.py` | 完整工作流（改动 → 补丁 → 回写 → 编译校验） |
| `smoke_windows.py` | 窗口级冒烟 |

## 解决方案

`QScope.Tests.sln` 把 8 个测试项目放在一起，便于一次构建：

```powershell
dotnet build tests\QScope.Tests.sln -c Debug
```

夹具工程（`fixtures/wpf_app/WpfApp.csproj`）**不**在此解决方案内——它是要被探测的目标，
不是测试本身，由测试按路径参数启动。

## 约定

- 需要桌面的测试**不进 CI**，也不进 `run_all.py`；CI 只跑纯逻辑脚本与构建。
- 临时目录一律固定名 + 运行前清空（WebView2 数据目录约 5MB/次，曾累积到 1.2GB）。
- 等待异步结果用**轮询到期望状态**，不要用固定 `sleep`（曾造成两处 flaky）。
