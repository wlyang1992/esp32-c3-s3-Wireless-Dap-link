# ESP32-C3 Wireless DAPLink & Dual High-Speed UART Bridge

**English** | [简体中文](README_zh.md)

A wireless CMSIS-DAP debugger and dual-channel high-speed UART-to-TCP bridge built from scratch on **ESP32-C3 SuperMini** (ESP-IDF v6.1), paired with a modern dark-themed native Windows desktop & system-tray utility (`C3DAPLinkTray.exe`, Win7/Win10/Win11 compatible) and wireless `pyOCD` / `GDB` bridge (`c3_pyocd.py`).

---

## Features

- **High-Speed Wireless SWD Debugging & Flashing (TCP Port `3240`)**
  - Hardware `SPI2` 3-Wire half-duplex + `IRAM_ATTR` direct register access (`GPSPI2`), supporting dynamic SWD clock scaling up to **`20 MHz`** (`10 MHz` max in Keil UI; `1–20 MHz` selectable in pyOCD UI).
  - Implements core CMSIS-DAP commands (including `0x7F` command batching) and the **elaphureLink `0x88` FlashOS Vendor Command engine** with a 4-frame TCP pipeline (~80–100 KB/s), plus automatic **Cortex-M7 (e.g., STM32H7) D-Cache / I-Cache flush and MPU disable** before FlashOS programming.
  - Smart idle-client preemption (>3s idle yields TCP `3240` to new clients while protecting active flashing) and fast TCP KeepAlive recovery.
- **Dual Independent High-Speed Wireless UART Channels (TCP Ports `8080` & `8081`)**
  - Uses both hardware UART peripherals (`UART1` and `UART0`) while routing ESP-IDF system logs to the built-in `USB_SERIAL_JTAG`.
  - Supports up to **2.5 Mbps** with large RX ring buffers (32 KB / 16 KB) and internal RX pull-ups to prevent floating-pin noise.
  - **Adaptive RFC2217 Support**: seamlessly compatible with raw TCP terminals (Xshell, MobaXterm, SSCOM) while automatically syncing baud rate, data bits, stop bits, and parity when used with virtual COM port tools (e.g., HW VSP3 with NVT enabled). Baud rates persist across reboots via NVS.
- **Built-in Web Console & Wi-Fi Scan Provisioning (HTTP Port `80`)**
  - Visit `http://<device-ip>/` to switch baud rates for both UART channels or trigger a hardware target reset (`nRESET`).
  - Dedicated `/wifi` page automatically scans nearby 2.4 GHz networks (deduplicated & sorted by RSSI) for click-to-connect provisioning.
  - Automatically falls back to setup AP **`C3-DAPLink-Setup`** (password: `12345678`, portal: `http://192.168.4.1/wifi`) after 5 failed reconnects, or immediately on demand by holding the onboard **BOOT button (`GPIO9`) for 3 seconds**.
- **Modern Dark WPF Desktop & Tray Client (`espDapPc/C3DAPLinkTray.exe`) + Patched Keil Driver**
  - Pure `.NET Framework 4.x` WPF + WinForms single executable (~170 KB), **100% compatible with Windows 7 SP1 / Windows 10 / Windows 11** with zero WebView2 or external runtime dependencies, supporting **6-language live UI switching** (English, 简体中文, Русский, 日本語, Deutsch, Español).
  - **Multi-Device Management & Live Heartbeat**: save & switch between multiple ESP32-C3 devices with custom aliases, multi-NIC **UDP (`3241`) LAN discovery**, glowing Online/Connecting/Offline header badge, and 3-second idle UDP heartbeat detection (detects USB unplug within 4–6 seconds).
  - **Dual Work Modes**: switch seamlessly between **Keil Mode (`elaphureLink`)** and **pyOCD Mode (`Flash / Read / GDB :3333`)**, with an explicit manual **`GDB :3333 [ON/OFF]`** toggle (default OFF for zero idle SWD polling).
  - **Live GPIO Pin Remapping & Universal Keil Driver Installer**: dynamically read/save all 7 ESP32-C3 pins (NVS persistent), and one-click install the bundled statically linked, zero-dependency patched `elaphureLink.dll` (removes upstream `Todo: Autodetect Reset Type` and `Todo: HW Chip Reset after flash load` popups).
- **Standalone Offline Flash Programmer (4 MB Flash / 2.75 MB Dedicated Partition)**
  - Custom `partitions.csv` allocates **2.75 MB** (`0x140000–0x400000`) on ESP32-C3 SuperMini (`ESP32C3FN4` 4 MB) to store a self-contained `C3OF` offline bundle (FlashOS algorithm + sector/page tables + blank-page-compressed firmware + CRC32).
  - Supports full Bootloader+App `.bin` dumps (automatically skipping all-`0xFF` blank pages) as well as `.hex`/`.elf`/`.axf` from any Keil Pack or built-in pyOCD target, uploaded via Wi-Fi (`POST /api/offline/upload`, no target board required during upload).
  - **One-Button Offline Operation (No PC / No Wi-Fi needed)**: short-press the onboard **`BOOT` button (`GPIO9`)** to flash targets standalone (long-press 3s still launches Wi-Fi setup AP). Supports **auto-unlocking existing RDP Level 1** before flashing, **optional auto-enable RDP Level 1** after flashing, and hardware **Connect-Under-Reset** fallback.
  - **Clear Onboard LED (`GPIO8`) Feedback**: 1s slow blink on button trigger → 250ms rhythmic blink while flashing → **solid ON** on success / **solid OFF** on failure (locked until next trigger).
- **Wireless `pyOCD` Flasher, Cloner & VS Code GDB Bridge (`espDapPc/c3_pyocd.py`)**
  - **Keil CMSIS-Pack Inheritance**: automatically parses Keil `TOOLS.INI` (`RTEPATH`) to inherit all installed DFP packs (STM32, AT32, GD32, MM32, N32, PY32, etc.) and populate target MCUs (disables pack anti-clone debug sequences for full compatibility with pin-compatible MCUs).
  - **ESP32-C3 `0x88` FlashOS Streaming Turbo**: drives any Keil `.FLM` or built-in Flash algorithm over C3's `0x88` 4-frame TCP pipeline with dual-bank support (e.g., STM32H743 Bank1+Bank2), split **Erase** & **Program** progress bars, and `1–20 MHz` SWD clock selection.
  - **Full Toolbox**: flash `.hex`/`.elf`/`.axf`/`.bin` (with `.bin` start address setting to protect Bootloaders), **Read Flash** to `.hex`/`.bin`, **`.bin` ↔ `.hex` conversion**, **Clone Dump to Target**, **Full Chip Erase**, and **Wireless RDP Level 1 Lock & Unlock** for **STM32H7 / F4 / F2 / F7 / F1 / F0 / F3 / G4 / L4 / G0 / WB / WL** (plus GD32/APM32).
  - **VS Code Wireless Debugging**: turn on `GDB :3333 [ON]` to debug GCC `.elf` or Keil `.axf` projects wirelessly via `Cortex-Debug` + `arm-none-eabi-gdb` (with local ELF code caching).

---

## Default Pin Mapping (Remappable at Runtime via PC Tool)

| Function | Default Pin (ESP32-C3 SuperMini) | Notes |
| :--- | :--- | :--- |
| UART 1 TX | `GPIO4` | TCP Port `8080` (connect to target RX) |
| UART 1 RX | `GPIO3` | TCP Port `8080` (connect to target TX, internal pull-up) |
| SWD nRESET | `GPIO2` | Open-drain (connect to target NRST) |
| SWD SWCLK | `GPIO1` | Hardware SPI2 SCLK |
| SWD SWDIO | `GPIO0` | Hardware SPI2 3-Wire bidirectional MOSI |
| UART 2 TX | `GPIO20` | TCP Port `8081` (connect to 2nd target RX) |
| UART 2 RX | `GPIO21` | TCP Port `8081` (connect to 2nd target TX, internal pull-up) |
| Status LED | `GPIO8` | Onboard blue LED (Wi-Fi: slow/solid/fast; Offline flash: 1s slow → 250ms blink → solid ON = OK / OFF = fail) |
| BOOT Button | `GPIO9` | Onboard BOOT button (**short press = trigger offline flash**; **hold 3s = launch setup AP**) |

---

## Quick Start

### 1. Build & Flash Firmware (ESP-IDF v5.x / v6.1)
```powershell
idf.py set-target esp32c3
idf.py build flash monitor
```
On first boot without saved credentials, connect to Wi-Fi **`C3-DAPLink-Setup`** (`12345678`) and open `http://192.168.4.1/wifi` to select your 2.4 GHz network.

### 2. Run PC Client (Keil Mode or pyOCD / VS Code GCC Mode)
1. Launch `espDapPc/C3DAPLinkTray.exe` (double-click the tray icon to open the Modern Dark Dashboard).
2. **Keil Mode**: close Keil MDK, open **Settings → Install / Update Patched Keil Driver** (or run `espDapPc/driver/Install_Keil_Driver.bat`), select your Keil directory, then choose **elaphureLink Debugger** in Keil `Options for Target → Debug`.
3. **pyOCD / GCC / Standalone Flash Mode** (requires `pip install pyocd`): switch to **pyOCD Mode**, open **Flash & Read** to select an inherited Keil Pack & Target MCU, pick SWD clock (`1–20 MHz`), and flash `.hex`/`.elf`/`.axf`/`.bin`, read/clone Flash, Chip Erase, or Lock/Unlock RDP wirelessly. Toggle **`GDB :3333 [ON]`** on the Dashboard when debugging in VS Code (`Cortex-Debug`).
4. **Offline Programmer Mode**: open **Offline Flash** in the sidebar, optionally check **Auto-enable RDP Level 1**, and click **Pack & Upload to C3**. Once uploaded, unplug PC, power the C3, wire SWD to any target board, and **short-press the `BOOT` button** to flash standalone (power-cycle the target board once if RDP Level 1 was enabled).

### 3. Rebuild PC Client (No Visual Studio Required, Win7–Win11 Compatible)
```powershell
$wpf = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:espDapPc\esp32.ico /out:espDapPc\C3DAPLinkTray.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xaml.dll /r:"$wpf\PresentationFramework.dll" /r:"$wpf\PresentationCore.dll" /r:"$wpf\WindowsBase.dll" espDapPc\C3DAPLinkTray.cs espDapPc\MainWindow.cs
```

---

## Acknowledgements
- Wireless proxy architecture and `0x88` FlashOS vendor command protocol are compatible with [windowsair/elaphureLink](https://github.com/windowsair/elaphureLink) and inspired by [windowsair/wireless-esp8266-dap](https://github.com/windowsair/wireless-esp8266-dap).
