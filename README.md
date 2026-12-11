# BlackShark-PS-Battery-Tray

[中文](#中文说明) | [English](#english)

---

## 中文说明

一个轻量级 Windows 系统托盘电量监控工具，专为在 PC 上使用 **Razer BlackShark V2 Pro for PlayStation（旋风黑鲨 V2 专业版 PlayStation 联名版）** 的用户打造。

> **测试型号 / Tested Model**：`Razer BlackShark V2 Pro (PlayStation)` — 2.4GHz 接收器硬件 ID：`VID_1532 & PID_1014`

### 为什么需要这个工具？

雷蛇官方 PC 端雷云（Razer Synapse）不支持 PlayStation 版的黑鲨 V2 Pro，在 Windows 上无法查看电量。虽然开源项目 [Sapd/HeadsetControl](https://github.com/Sapd/HeadsetControl) 已支持读取该型号（`1532:1014`）的电量，但在实际使用中存在两个痛点：
1. 只有命令行，没有常驻任务栏的电量图标。
2. 该型号的 2.4G 接收器在读取电量时会短暂切换到远程查询模式；如果**正在播放音频**或**连续多次查询**，接收器容易卡死在查询模式导致没声音。

### 核心特性

- **纯被动 USB HID 监听（v2.0 零断音）**：直接通过 Windows 原生 HID API 监听 `1532:1014`（Usage Page `0xFF00`, Usage `0x0001`）在正常音频模式下主动推送的电量与充电状态帧（`id 0x21` / `0x2a`）。**全程不切换接收器模式，彻底告别断音**，电量每变化 1% 或插拔充电线都会实时更新。
- **动态任务栏电量图标**：圆形数字徽章，支持颜色状态区分（绿色充足 / 橙色 ≤45% / 红色 ≤20% / 蓝色充电中 / 灰色未连接）。
- **可选初始读取**：启动时若同目录存在 `headsetcontrol.exe` 且当前无音频播放，会自动读取一次初始电量；之后全程纯被动监听，不再定时轮询。
- **零外部运行库依赖**：纯 C# WinForms 编写，使用 Windows 自带的 `.NET Framework 4.x` 编译即可运行，支持右键一键开启「开机自动启动」。

### 使用方法

1. 从 [Sapd/HeadsetControl Releases](https://github.com/Sapd/HeadsetControl/releases) 下载 Windows 版（`headsetcontrol-windows-x86_64.exe`），重命名为 `headsetcontrol.exe`。
2. 从本仓库的 **Releases** 下载 `BlackSharkBattery.exe`（或运行 `build.bat` 自行编译）。
3. 将 `BlackSharkBattery.exe` 和 `headsetcontrol.exe` 放在**同一个文件夹**下，双击运行 `BlackSharkBattery.exe`。
4. 在右下角任务栏找到电量图标（若在 `^` 隐藏区，直接拖到外面常驻即可）：
   - **左键点击**：手动刷新电量（10 秒冷却，播放音频时自动跳过）
   - **右键菜单**：查看电压、立即刷新、勾选「开机自动启动」、退出

### 自行编译

无需安装 Visual Studio，直接双击运行 `build.bat`（调用 Windows 系统自带的 `csc.exe`）即可生成 `BlackSharkBattery.exe`。

---

## English

A lightweight Windows system tray battery monitor designed for PC users of the **Razer BlackShark V2 Pro for PlayStation**.

> **Tested Model**: `Razer BlackShark V2 Pro (PlayStation)` — 2.4GHz HyperSpeed Wireless Dongle (`USB VID: 0x1532, PID: 0x1014`)

### Why This Tool?

Razer Synapse on Windows does not support the PlayStation edition of the BlackShark V2 Pro. While [Sapd/HeadsetControl](https://github.com/Sapd/HeadsetControl) supports reading battery levels for `1532:1014`, two practical issues remain on Windows:
1. It is a CLI tool without a persistent system tray indicator.
2. Reading battery on `1532:1014` requires temporarily switching the 2.4GHz dongle into remote mode. Triggering queries **while audio is playing** or **clicking repeatedly** can cause the dongle to get stuck and lose audio until replugged.

### Features

- **Pure Passive USB HID Listener (v2.0, Zero Audio Dropouts)**: Uses Windows native HID APIs to passively listen to unsolicited battery & charging notification frames (`id 0x21` / `0x2a`) pushed by `1532:1014` (Usage Page `0xFF00`, Usage `0x0001`) in normal audio mode. **Never switches the dongle to remote mode** — updates in real time on every 1% change or charger plug/unplug.
- **Dynamic Tray Icon**: Crisp circular battery percentage badge with color indicators (Green = good, Orange ≤45%, Red ≤20%, Blue = charging, Gray `--` = disconnected).
- **Optional One-Time Initial Read**: If `headsetcontrol.exe` is present in the same folder and no audio is playing, performs a single initial read on startup, then relies purely on passive HID notifications with no periodic polling.
- **Zero External Runtime Dependencies**: Single-file C# WinForms app compiled with Windows' built-in `.NET Framework 4.x`, with a built-in auto-start toggle.

### Usage

1. Download the Windows binary (`headsetcontrol-windows-x86_64.exe`) from [Sapd/HeadsetControl Releases](https://github.com/Sapd/HeadsetControl/releases) and rename it to `headsetcontrol.exe`.
2. Download `BlackSharkBattery.exe` from this repository's **Releases** (or build it yourself with `build.bat`).
3. Place both `BlackSharkBattery.exe` and `headsetcontrol.exe` in the **same folder**, then run `BlackSharkBattery.exe`.
4. Check the Windows system tray (drag it out of the `^` overflow area to pin it):
   - **Left-click**: Refresh battery manually (10s cooldown; skipped if audio is playing)
   - **Right-click**: View voltage, refresh, toggle auto-start on boot, or exit

### Build from Source

No Visual Studio required. Simply run `build.bat` (uses Windows' built-in `.NET Framework 4.0 csc.exe`) to compile `BlackSharkBattery.exe`.

### Credits

- Powered by [Sapd/HeadsetControl](https://github.com/Sapd/HeadsetControl) for USB HID battery reading.
