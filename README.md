# QuickShot

<p align="center">
  <a href="https://github.com/MeliodasYa/QuickShot/releases/latest">
    <img src="https://img.shields.io/github/v/release/MeliodasYa/QuickShot?label=Release&color=07c160" alt="Latest Release" />
  </a>
  <a href="https://github.com/MeliodasYa/QuickShot/releases">
    <img src="https://img.shields.io/github/downloads/MeliodasYa/QuickShot/total?label=Downloads&color=2563eb" alt="Downloads" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/github/license/MeliodasYa/QuickShot?label=License" alt="License" />
  </a>
  <img src="https://img.shields.io/badge/.NET-10%20WinForms-512bd4" alt=".NET 10 WinForms" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11-0078d4" alt="Windows" />
</p>

一款 **QQ / 微信截图同级强度**、轻量原生零依赖、零延迟的 Windows 截图神器（基于 **.NET 10 WinForms + 原生 Win32 GDI + WinRT 离线 OCR** 构建，单文件仅约 250 KB）。

> QQ/WeChat-grade, zero-latency Windows screenshot utility built with .NET 10 WinForms, native Win32 GDI, UI Automation window snapping, and zero-dependency offline WinRT OCR.

## 核心特性（v2.0.1）

- **全局快捷键 `Alt + A`（默认低优先级让位，不抢微信 / QQ）**：
  - 默认绑定 `Alt + A` 并开启「**优先微信 / QQ 截图（热键让位）**」：QuickShot 永不持久霸占系统热键，无论微信/QQ 先启动还是后启动都能优先响应 `Alt + A`；
  - 当微信/QQ 未开启或未占用 `Alt + A` 时，QuickShot 通过 0.1ms 实时探测无缝兜底接管；也可随时单击右下角托盘图标直接调用 QuickShot，或在托盘菜单中切换为强接管模式 / `Ctrl + Alt + A` / `F1` / `PrintScreen`。
- **智能窗口与 UI 控件自动吸附**：
  - 呼出截图后鼠标滑过任意窗口、任务栏、浏览器面板或控件，实时高精度贴合（基于 `DWMWA_EXTENDED_FRAME_BOUNDS` 剔除 Windows 阴影虚边 + 后台 COM UI Automation 子元素识别）；
  - 单击直接锁定选区，拖拽无缝转为自由框选；悬停时按 `Tab` 可在「子控件 / 整窗」间切换，随时按 `Ctrl + A` 全选当前屏幕。
- **实时高清像素放大镜 + 取色器**：
  - 实时显示像素网格、精确坐标与色值；按 `Shift` 在 **HEX / RGB** 间切换，按 **`C`** 一键复制当前像素色值到剪贴板。
- **QQ / 微信全套专业标注工具栏**：
  - **图形与标记**：矩形（`R`，`Shift` 正方形）、椭圆（`O`，`Shift` 正圆）、QQ/微信同款流线实心渐变箭头（`A`）、平滑曲线画笔（`P`）、半透明荧光高亮笔（`H`，`Shift` 直线）、**像素马赛克 + 高斯模糊**双模式实时打码（`M`）、原生中文 IME 文字输入（`T`）、自动递增序号标记（`N`）；
  - **独立悬浮属性条**：3 档粗细/字号 + 6 经典色板（马赛克模式下自动切换「像素打码 / 高斯模糊」开关）+ 无限步撤销/重做（`Ctrl + Z` / `Ctrl + Y`）。
- **桌面悬浮贴图（`F3`）**：
  - 一键将含标注的截图置顶贴在桌面上，支持左键拖拽、**滚轮无级缩放（20%–400%）**、**`Ctrl + 滚轮` 调节透明度（20%–100%）**、右键复制/另存/OCR 提取文字与多图管理。
- **离线极速文字识别 OCR（`Ctrl + O`）**：
  - 原生零依赖调用 Windows 10/11 内置 **WinRT `OcrEngine`**，纯本地离线运行（约 100ms 出结果，零联网、零 API 费用），自动对小字 2× 高清放大并智能清理中文字间多余空格，支持一键复制与合并换行。
- **滚动长截图（`L`）**：
  - 支持「自动平滑滚动」与「手动滚轮拼接」双模式，采用高速行模板重叠匹配算法自动跳过固定顶栏与右侧滚动条，无缝拼接超长网页与聊天记录，支持撤销上一帧、直接复制、保存或贴图。
- **高刷零卡顿 & 高 DPI 无损清晰度**：
  - 保留原生 Win32 GDI 设备相关位图（DDB）与脏矩形局部重绘架构，`PerMonitorV2` 1:1 物理像素输出，并支持「延迟 3 秒截图」（轻松截取右键菜单与悬浮气泡）与开机静默自启。

## 使用说明

1. 从 [Releases](https://github.com/MeliodasYa/QuickShot/releases/latest) 下载 `QuickShot.exe` 并直接运行（需本机已安装 **.NET 10 Desktop Runtime**）。
2. 按 **`Alt + A`** 或左键单击右下角绿色取景框托盘图标即可开始截图。

### 快捷键与操作速查

| 操作 / 快捷键 | 说明 |
| :--- | :--- |
| `Alt + A` / 单击托盘图标 | 0ms 进入智能窗口/控件识别截图 |
| 单击高亮窗口 / 拖拽任意区域 | 锁定窗口选区或自由拉框 |
| `Tab`（悬停时） | 切换「子控件精准吸附 / 整窗吸附」 |
| `C` / `Shift`（悬停或框选时） | 复制当前像素色值 / 切换 HEX 与 RGB 格式 |
| `Ctrl + A` | 一键全选当前光标所在屏幕 |
| `R` / `O` / `A` / `P` / `H` / `M` / `T` / `N` | 矩形 / 椭圆 / 箭头 / 画笔 / 荧光笔 / 马赛克模糊 / 文字 / 序号（也可按数字 `1`–`8`） |
| `Ctrl + Z` / `Ctrl + Y` | 撤销 / 重做标注 |
| `F3` | 贴图到桌面（滚轮缩放，`Ctrl + 滚轮` 调透明度） |
| `Ctrl + O` | 离线文字识别 OCR（支持中英文） |
| `L` | 启动滚动长截图（自动滚动 + 手动滚轮拼接） |
| 双击选区 / `Enter` / `Space` / `Ctrl + C` | 复制成品图到剪贴板并关闭 |
| `Ctrl + S` | 另存为 PNG / JPEG / BMP（自动记忆目录） |
| 方向键 / `Shift` + 方向键 | 1px 精细微调 / 10px 快速微调选区位置 |
| 右键 / `Esc` | 依次取消当前工具 → 重选区域 → 退出截图 |

## 从源码编译发布

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o publish
```

生成的单文件可执行程序位于 `publish\QuickShot.exe`。

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
