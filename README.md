# GPD Pocket 4 Touchpad Drag-Lock Fix (`GpdTouchpadFix`)

一个零依赖、超轻量（~15 KB）的 Windows 系统托盘小工具，用于解决 **GPD Pocket 4** 自带触控板**点两次后自动触发长按拖动（Tap-and-Drag / Drag-Lock）**的问题。

> A tiny (~15 KB), zero-dependency Windows tray utility that disables the sticky firmware tap-and-drag lock on the **GPD Pocket 4** built-in touchpad (`VID_258A&PID_000C`), while keeping normal clicks, double-clicks, external mice, and optional middle-button dragging intact.

---

## 为什么会出现这个问题？ / Why This Happens

GPD Pocket 4 自带触控板（`USB\VID_258A&PID_000C`）在固件层被模拟为普通 USB 鼠标（`HID-compliant mouse`），而非 Windows Precision Touchpad，因此 Windows 设置中的触控板选项无法关闭其手势行为。

实测其固件逻辑如下：
- 每次轻点触控板，固件会先发出 `L_DOWN`，然后延迟约 **355 ms** 再发出 `L_UP`。
- 如果在 355 ms 窗口内再次触碰并滑动，固件会取消 `L_UP` 并持续按住左键，从而意外触发长按拖动。

---

## 功能特性 / Features

- **精准设备隔离**：通过 Windows Raw Input（`WM_INPUT`）识别硬件 ID `VID_258A&PID_000C`，**仅对自带触控板生效**，完全不影响外接鼠标或蓝牙触控板。
- **零误拖保护**：当检测到自带设备左键按下且光标移动达到 `3px` 时，在 Windows 启动拖拽前立即补发左键抬起并吞掉固件延迟发出的 `L_UP`；正常单击与双击不受影响。
- **实体中键智能拖拽**：由于机身实体左键与触控板共用同一 USB HID 鼠标接口，可**按住机身左侧实体中键 + 滑动触控板**代替左键拖动（短按实体中键依然是正常的中键点击）。
- **便捷控制**：
  - 双击系统托盘图标，或按快捷键 **`Ctrl + Alt + Shift + T`** 随时一键暂停 / 恢复拦截。
  - 右键托盘图标可自由切换防误拖开关、中键拖动开关、**开机自动启动**，并查看已拦截次数。
- **零依赖**：直接使用 Windows 自带 `.NET Framework 4.x` 运行，单文件 ~15 KB，无需安装额外运行库或驱动。

---

## 使用方式 / Usage

### 直接下载
前往本仓库的 [Releases](../../releases) 页面下载最新版的 `GpdTouchpadFix.exe`，双击运行即可在系统托盘看到绿色小图标。

### 自行编译
Windows 10 / 11 自带 `.NET Framework 4.x` 编译器，无需安装 Visual Studio，直接运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

即可在项目根目录生成 `GpdTouchpadFix.exe`。

### 命令行参数（可选）
- `GpdTouchpadFix.exe --enable-autostart`：启动并写入当前用户开机自启。
- `GpdTouchpadFix.exe --disable-autostart`：启动并移除开机自启。

---

## License

[MIT](LICENSE)
