# QScope 设计规范（Design System）

> 唯一出处：`sdk/QScope.Sdk/Design.cs`。界面上的间距、圆角、字号**只允许**从这里取值。
> 颜色走 `Design.Res(key, fallback)`，正式色定义在 `host/QScope.Host/App.xaml`，这里只存兜底。

## 为什么要有这个文件

欢迎窗第一版里出现过 `176`、`margin(6,0,16,0)`、`alpha 24/26/105` 这种数字——每个都是
当时试出来的，没有两个来自同一套逻辑。结果就是：改一处、歪一处，谁也说不清
「正确」长什么样。数值只有来自同一个刻度，界面才会自动长成一家人。

## 间距（4pt 网格）

| 令牌 | 值 | 用途 |
|---|---|---|
| `SpaceXs` | 4 | 图标与文字、标签内文字与边 |
| `SpaceS` | 8 | 相关元素之间、容器内边距（紧凑） |
| `SpaceM` | 12 | 分组内条目间距、footer 与内容 |
| `SpaceL` | 16 | 分组之间、内容与窗口边缘 |
| `SpaceXl` | 24 | 大分区之间 |
| `SpaceXxl` | 32 | 页面级留白（首页边缘） |

**禁止** 6、10、14、18、20 等非刻度值。

## 圆角

| 令牌 | 值 | 用途 |
|---|---|---|
| `RadiusS` | 6 | 按钮、徽标、小标签 |
| `RadiusM` | 10 | 卡片、弹窗外框（ModalShell） |
| `RadiusL` | 16 | 大容器（欢迎窗列表容器） |
| `RadiusXl` | 22 | 图标、头像裁切 |

## 字号

| 令牌 | 值 | 行高 | 用途 |
|---|---|---|---|
| `FontCaption` | 11 | 15 | 辅助说明、标签、版本号 |
| `FontBody` | 12.5 | 18 | 正文、列表项主文字 |
| `FontSubtitle` | 14 | 20 | 小节标题 |
| `FontTitle` | 17 | 24 | 窗口标题 |
| `FontDisplay` | 22 | 28 | 品牌名、统计大数字 |

**禁止**出现刻度之外的字号（欢迎窗第一版同时用过 10/10.5/11/11.5/12/12.5/14/20/21）。

## 颜色

正式定义在 `App.xaml`（BgBrush / PanelBrush / TextBrush / TextDimBrush / BorderBrush /
AccentBrush / OkBrush / WarnBrush / DangerBrush）。代码里一律：

```csharp
Foreground = Design.Res("TextBrush", Design.FallbackText);
```

半透明叠加（压在图片上的遮罩、容器底色）允许用 `Color.FromArgb`，但 alpha 只允许
`22 / 26 / 40 / 52 / 105` 这几档（对应约 9% / 10% / 16% / 20% / 41%）。

## 组件模式

### 状态标签（已安装 / 可下载 / 失败…）

- 高度 ≈ 18：`Padding(8,1,8,1)` + `RadiusS` + `FontCaption`
- 底色 = 语义色（Ok / Border），文字 = 深色（浅底）或白色（深底）

### 竖排列表（欢迎窗、架构窗口）

- 外层：圆角容器 `RadiusL`，半透明白底 alpha 22、边 alpha 52，内边距 `SpaceM`
- 行：透明底 + 底部 1px 分隔线（alpha 30），上下 `SpaceS`
- 行内：主文字 `FontBody` + 辅助文字 `FontCaption`，右侧对齐状态标签
- 超出高度 → **容器内部滚动**，footer/按钮永远独立于列表之外

### 弹窗（ModalShell）

- 标题 `FontSubtitle`，内容边距 22（历史遗留，迁到 `SpaceXl` 列入待办）
- 按钮排布：次要动作左、主按钮右，主按钮用 AccentBtn 样式

## 什么时候允许破例

1. **第三方约束**（系统图标尺寸、图片原始比例）；
2. **光学修正**：视觉对齐与数学对齐差 1–2px 时（如中文与拉丁基线）；
3. 破例必须写注释说明原因，且不得进入通用组件。

除此之外，改数值先改 `Design.cs`，再让界面引用它。
