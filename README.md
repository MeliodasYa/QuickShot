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

一款轻量、原生、零延迟的 Windows 右下角系统托盘极简截图工具（基于 **.NET 10 WinForms + Win32 GDI** 构建）。

> Minimalist, zero-latency Windows system-tray screenshot utility built with .NET 10 WinForms and native Win32 GDI — fullscreen-first capture, seamless region cropping, live pixel magnifier, and PerMonitorV2 high-DPI clarity.

## 核心特性

- **右下角托盘一键触发**：左键单击系统托盘绿色取景框图标，0ms 即刻进入截图；支持「开机自启动」，并在移动可执行文件位置后自动更新自启路径。
- **优先全屏，无缝局部裁切**：
  - 进入截图后默认选定当前所在屏幕，直接双击、按 `Enter` / `Space` / `Ctrl + C` 或点击「完成」即可复制全屏。
  - 在画面任意位置按住左键拖拽（超过 4px），或拖动四边/四角 8 个控制点，即可无缝切换为局部框选与微调；随时按 `Ctrl + A` 一键切回当前全屏。
- **高帧率零卡顿渲染**：
  - 采用原生 Win32 GDI 设备相关位图（DDB）、`AlphaBlend` 一次性预烘焙暗化底图与脏矩形局部重绘，高刷屏幕（如 165Hz）下拖动鼠标依然流畅跟手。
- **实时像素放大镜**：框选或调整边界时跟随光标显示局部像素网格、精确坐标与 HEX 颜色值。
- **高 DPI 点对点无损清晰度**：启用 `PerMonitorV2` 高 DPI 感知，按物理像素 1:1 抓取并导出完全不透明的图片（`Format32bppRgb`），支持导出 PNG / JPEG / BMP，并对剪贴板与文件保存异常提供容错保护。

## 使用说明

1. 从 [Releases](https://github.com/MeliodasYa/QuickShot/releases/latest) 下载 `QuickShot.exe` 并直接运行（需本机已安装 **.NET 10 Desktop Runtime**）。
2. 左键单击右下角绿色取景框图标即可开始截图（首次运行会自动开启开机自启动，右键菜单可随时取消）。

### 快捷键与操作速查

| 操作 / 快捷键 | 说明 |
| :--- | :--- |
| 左键单击托盘图标 | 0ms 进入当前屏幕全屏选区 |
| 拖拽画面 / 拖动 8 个控制点 | 无缝切换并微调局部选区 |
| 双击选区 / `Enter` / `Space` / `Ctrl + C` | 复制选区到剪贴板并关闭 |
| `Ctrl + S` / 点击「保存」 | 另存为 PNG / JPEG / BMP（自动记忆上次目录） |
| `Ctrl + A` | 重新全选当前光标所在屏幕 |
| `↑` `↓` `←` `→` | 1 像素精细微调选区位置 |
| `Shift` + 方向键 | 10 像素快速微调选区位置 |
| 右键 / `Esc` | 取消当前局部选区或直接退出截图 |

## 从源码编译发布

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o publish
```

生成的单文件可执行程序位于 `publish\QuickShot.exe`。

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
