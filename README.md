# ESP32-C3 Wireless DAPLink & Dual High-Speed UART Bridge

**English** | [简体中文](README_zh.md)

A wireless CMSIS-DAP debugger and dual-channel high-speed UART-to-TCP bridge built from scratch on **ESP32-C3 SuperMini** (ESP-IDF v6.1), paired with a lightweight native Windows system-tray utility (`C3DAPLinkTray.exe`).

---

## Features

- **High-Speed Wireless SWD Debugging & Flashing (TCP Port `3240`)**
  - Hardware `SPI2` 3-Wire half-duplex + `IRAM_ATTR` direct register access (`GPSPI2`), supporting dynamic clock scaling up to `20 MHz` (`10 MHz` max in Keil UI).
  - Implements core CMSIS-DAP commands (including `0x7F` command batching) and the **elaphureLink `0x88` FlashOS Vendor Command engine** with a 4-frame outstanding pipeline, plus automatic **Cortex-M7 (e.g., STM32H7) D-Cache / I-Cache flush and MPU disable** before FlashOS programming.
- **Dual Independent High-Speed Wireless UART Channels (TCP Ports `8080` & `8081`)**
  - Uses both hardware UART peripherals (`UART1` and `UART0`) while routing ESP-IDF system logs to the built-in `USB_SERIAL_JTAG`.
  - Supports up to **2.5 Mbps** with large RX ring buffers (32 KB / 16 KB) and internal RX pull-ups to prevent floating-pin noise.
  - **Adaptive RFC2217 Support**: seamlessly compatible with raw TCP terminals (Xshell, MobaXterm, SSCOM) while automatically syncing baud rate, data bits, stop bits, and parity when used with virtual COM port tools (e.g., HW VSP3 with NVT enabled). Baud rates persist across reboots via NVS.
- **Built-in Web Console & Wi-Fi Scan Provisioning (HTTP Port `80`)**
  - Visit `http://<device-ip>/` to switch baud rates for both UART channels or trigger a hardware target reset (`nRESET`).
  - Dedicated `/wifi` page automatically scans nearby 2.4 GHz networks (deduplicated & sorted by RSSI) for click-to-connect provisioning.
  - Automatically falls back to setup AP **`C3-DAPLink-Setup`** (password: `12345678`, portal: `http://192.168.4.1/wifi`) after 5 failed reconnects, or immediately on demand by holding the onboard **BOOT button (`GPIO9`) for 3 seconds**.
- **Native Windows Tray Utility (`espDapPc/C3DAPLinkTray.exe`) & Patched Keil Driver**
  - Lightweight (~22 KB) .NET Framework WinForms app with custom ESP32-C3 tray icon (green = connected, red = reconnecting) and **6-language live UI switching** (English default, 简体中文, Русский, 日本語, Deutsch, Español).
  - Automatic background reconnection every 2 seconds, optional Windows startup toggle, `FlashOS Fast Mode (0x88)` toggle, multi-NIC **UDP (`3241`) LAN device discovery**, quick dual-UART baud rate menus (up to `2.5M`), **live GPIO pin remapping dialog**, and a built-in **universal one-click Keil driver installer**.
  - Ships with a statically linked, zero-runtime-dependency patched `elaphureLink.dll` that fixes the upstream `Todo: Autodetect Reset Type` and `Todo: HW Chip Reset after flash load` popups.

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
| Status LED | `GPIO8` | Onboard blue LED (slow blink = connecting, solid = ready, fast blink = active) |
| Setup Button | `GPIO9` | Onboard BOOT button (hold 3s after boot to launch setup AP) |

---

## Quick Start

### 1. Build & Flash Firmware (ESP-IDF v5.x / v6.1)
```powershell
idf.py set-target esp32c3
idf.py build flash monitor
```
On first boot without saved credentials, connect to Wi-Fi **`C3-DAPLink-Setup`** (`12345678`) and open `http://192.168.4.1/wifi` to select your 2.4 GHz network.

### 2. Install Keil Driver & Run Tray Utility
1. Launch `espDapPc/C3DAPLinkTray.exe`.
2. Close Keil MDK, then right-click the ESP32 tray icon → **Install / Update Keil Driver...** (or double-click `espDapPc/driver/Install_Keil_Driver.bat`) to automatically detect your Keil directory, register `TOOLS.INI`, and install the patched `elaphureLink.dll` & `elaphureRddi.dll`.
3. Right-click the ESP32 tray icon → **Search LAN Devices** (`UDP 3241`) to find and connect to your board automatically.
4. In Keil MDK (`Options for Target → Debug`), select **elaphureLink Debugger**, open **Settings**, and start wireless flashing/debugging (`Autodetect`, `SYSRESETREQ`, `HW RESET`, and `Reset and Run` all work without popups).

### 3. Rebuild PC Tray Utility (No Visual Studio Required)
```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /platform:x64 /optimize+ /win32icon:espDapPc\esp32.ico /out:espDapPc\C3DAPLinkTray.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll espDapPc\C3DAPLinkTray.cs
```

---

## Acknowledgements
- Wireless proxy architecture and `0x88` FlashOS vendor command protocol are compatible with [windowsair/elaphureLink](https://github.com/windowsair/elaphureLink) and inspired by [windowsair/wireless-esp8266-dap](https://github.com/windowsair/wireless-esp8266-dap).
