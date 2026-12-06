# QuickShot

一款轻量、原生、零延迟的 Windows 右下角系统托盘极简截图工具（基于 **.NET 10 WinForms + Win32 GDI** 构建）。

## 核心特性

- **右下角托盘一键触发**：左键单击系统托盘绿色取景框图标，0ms 即刻进入截图；支持一键设置「开机自启动」。
- **优先全屏，无缝局部裁切**：
  - 进入截图后默认选定当前所在屏幕，直接双击、按 `Enter` / `Space` / `Ctrl + C` 或点击「完成」即可复制全屏。
  - 在画面任意位置按住左键拖拽（超过 4px），或拖动四边/四角 8 个控制点，即可无缝切换为局部框选与微调。
- **高帧率零卡顿渲染**：
  - 采用原生 Win32 GDI 设备相关位图（DDB）、`AlphaBlend` 一次性预烘焙暗化底图与脏矩形局部重绘，高刷屏幕（如 165Hz）下拖动鼠标依然流畅跟手。
- **实时像素放大镜**：框选或调整边界时跟随光标显示局部像素网格、精确坐标与 HEX 颜色值。
- **高 DPI 点对点无损清晰度**：启用 `PerMonitorV2` 高 DPI 感知，按物理像素 1:1 抓取并导出完全不透明的图片（`Format32bppRgb`），支持导出 PNG / JPEG / BMP。

## 使用说明

1. 从 [Releases](https://github.com/MeliodasYa/QuickShot/releases) 下载 `QuickShot.exe` 并直接运行（需本机已安装 **.NET 10 Desktop Runtime**）。
2. 左键单击右下角绿色取景框图标即可开始截图（首次运行会自动开启开机自启动，右键菜单可随时取消）。
3. 常用操作：
   - **双击选区 / `Enter` / `Space` / `Ctrl + C` / 点击「完成」**：复制截图到剪贴板并关闭
   - **`Ctrl + S` / 点击「保存」**：另存为 PNG / JPEG / BMP 文件（自动记忆上次保存目录）
   - **方向键**：微调局部选区位置 1 像素
   - **右键 / `Esc`**：取消当前局部选区或直接退出截图

## 从源码编译发布

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o publish
```

生成的单文件可执行程序位于 `publish\QuickShot.exe`。
