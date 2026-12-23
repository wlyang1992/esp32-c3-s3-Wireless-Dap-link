# ESP32-C3 无线 DAPLink & 双路高速无线串口

[English](README.md) | **简体中文**

基于 **ESP32-C3 SuperMini**（ESP-IDF v6.1）从零实现的**无隔离无线 DAPLink 调试器**与**双路高速无线串口监控方案**，配套轻量级 Windows 原生系统托盘工具（`C3DAPLinkTray.exe`）。

---

## 核心特性

- **高速无线 SWD 调试与烧录（TCP 端口 `3240`）**
  - 利用 ESP32-C3 硬件 `SPI2` 3-Wire 半双工 + `IRAM_ATTR` 寄存器直写（`GPSPI2`），支持 Keil 动态调速（最高支持 `20 MHz`，Keil 界面上限 `10 MHz`）。
  - 完整实现 CMSIS-DAP 核心命令（含 `0x7F` 多命令打包）以及 **elaphureLink `0x88` FlashOS 私有加速引擎**（4 帧并发流水线），并在烧录前自动处理 **Cortex-M7（如 STM32H7）的 D-Cache / I-Cache 刷新与 MPU 关闭**，大幅提升大体积固件无线烧录速度与兼容性。
- **双路独立高速无线串口（TCP 端口 `8080` / `8081`）**
  - 同时启用两个独立硬件串口（`UART1` 与 `UART0`），系统调试日志走内置 `USB_SERIAL_JTAG`，互不干扰。
  - 支持高达 **1.5 Mbps ~ 2.5 Mbps** 波特率，内置超大 RX 环形缓存（32 KB / 16 KB）及 RX 内部上拉电阻（拔线零乱码）。
  - **自适应 RFC2217 协议**：兼容原始 TCP 监控（Xshell / MobaXterm / SSCOM），同时支持虚拟串口（如 HW VSP3 开启 NVT）自动同步波特率、数据位、停止位和校验位，并自动保存至 NVS 掉电记忆。
- **内置网页控制台与扫描配网（HTTP 端口 `80`）**
  - 浏览器打开 `http://<设备IP>/` 即可随时切换两路串口波特率、一键硬件复位目标板（`nRESET`）。
  - 独立 `/wifi` 扫描配网页面自动扫描附近 2.4 GHz 热点（按信号强度排序去重），点击选择热点即可输入密码连接。
  - 连续 5 次连不上 Wi-Fi，或开机后 **长按板载 BOOT 键（`GPIO9`）3 秒**，自动开启配网热点 **`C3-DAPLink-Setup`**（密码 `12345678`，配网地址 `http://192.168.4.1/wifi`）。
- **Windows 原生系统托盘工具（`espDapPc/C3DAPLinkTray.exe`）与修复版 Keil 驱动**
  - 纯原生 .NET WinForms 编写（仅约 22 KB），自定义 ESP32 芯片造型托盘图标（绿点=已连接，红点=断线重连中），支持 **6 国语言实时切换**（默认英文，支持简体中文 / 俄语 / 日语 / 德语 / 西语）。
  - 支持 **断线 2 秒自动重连**、**开机自启**、**FlashOS 高速加速 (`0x88`) 开关**、**多网卡 UDP（`3241`）局域网一键搜设备**、**右键快捷切换两路波特率（最高 2.5M）**、**图形化实时读取与动态重映射 7 个硬件管脚（NVS 掉电保存）**，以及内置 **万用一键安装/更新 Keil 驱动** 弹窗。
  - 随仓附带纯静态编译、零额外运行库依赖的修复版 `elaphureLink.dll`，彻底移除了原版 `Todo: Autodetect Reset Type` 和 `Todo: HW Chip Reset after flash load` 两个弹窗并补齐真实复位逻辑。

---

## 默认硬件引脚映射（支持 PC 端随时图形化重映射）

| 功能 | 默认引脚（ESP32-C3 SuperMini） | 说明 |
| :--- | :--- | :--- |
| 串口 1 TX | `GPIO4` | TCP 端口 `8080`（接目标板 RX） |
| 串口 1 RX | `GPIO3` | TCP 端口 `8080`（接目标板 TX，内置上拉） |
| SWD nRESET | `GPIO2` | 开漏输出（接目标板 NRST） |
| SWD SWCLK | `GPIO1` | 硬件 SPI2 时钟 |
| SWD SWDIO | `GPIO0` | 硬件 SPI2 3-Wire 双向数据 |
| 串口 2 TX | `GPIO20` | TCP 端口 `8081`（接第 2 路目标板 RX） |
| 串口 2 RX | `GPIO21` | TCP 端口 `8081`（接第 2 路目标板 TX，内置上拉） |
| 状态指示灯 | `GPIO8` | SuperMini 板载蓝灯（慢闪=联网/配网，常亮=就绪，快闪=通信中） |
| 配网按键 | `GPIO9` | SuperMini 板载 BOOT 键（开机后长按 3 秒强制开配网热点） |

---

## 快速开始

### 1. 编译与烧录固件（ESP-IDF v5.x / v6.1）
```powershell
idf.py set-target esp32c3
idf.py build flash monitor
```
首次上电未配置 Wi-Fi 时，手机/电脑连接热点 **`C3-DAPLink-Setup`**（密码 `12345678`），浏览器打开 `http://192.168.4.1/wifi` 扫描选择你的 2.4 GHz Wi-Fi 即可。

### 2. 安装 Keil 驱动并运行托盘工具
1. 双击运行 `espDapPc/C3DAPLinkTray.exe`；
2. 先关闭 Keil，右键右下角 ESP32 托盘图标 → **一键安装 / 更新 Keil 驱动...**（或直接双击 `espDapPc/driver/Install_Keil_Driver.bat`），自动识别 Keil 目录、注册 `TOOLS.INI` 并安装修复版 `elaphureLink.dll` 与 `elaphureRddi.dll`；
3. 右键托盘图标 → **Search LAN Devices（搜索局域网设备）** 自动发现并连接你的 C3；
4. 在 Keil `Options for Target → Debug` 中选择 **`elaphureLink Debugger`**，打开 `Settings` 即可无线下载与调试（`Autodetect`、`SYSRESETREQ`、`HW RESET` 与 `Reset and Run` 均已修复，零弹窗）。

### 3. 重新编译 PC 托盘程序（Windows 原生免装 Visual Studio）
```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /platform:x64 /optimize+ /win32icon:espDapPc\esp32.ico /out:espDapPc\C3DAPLinkTray.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll espDapPc\C3DAPLinkTray.cs
```

---

## 致谢
- 无线代理协议与 `0x88` FlashOS 加速协议兼容 [windowsair/elaphureLink](https://github.com/windowsair/elaphureLink)，灵感参考 [windowsair/wireless-esp8266-dap](https://github.com/windowsair/wireless-esp8266-dap)。
