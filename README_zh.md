# ESP32-C3 无线 DAPLink & 双路高速无线串口

[English](README.md) | **简体中文**

基于 **ESP32-C3 SuperMini**（ESP-IDF v6.1）从零实现的**无隔离无线 DAPLink 调试器**与**双路高速无线串口监控方案**，配套现代化深色界面 Windows 原生桌面/托盘工具（`C3DAPLinkTray.exe`，完美兼容 Win7/Win10/Win11）以及无线 `pyOCD` / `GDB` 桥接工具（`c3_pyocd.py`）。

---

## 核心特性

- **高速无线 SWD 调试与烧录（TCP 端口 `3240`）**
  - 利用 ESP32-C3 硬件 `SPI2` 3-Wire 半双工 + `IRAM_ATTR` 寄存器直写（`GPSPI2`），支持动态调速最高 **`20 MHz`**（Keil 界面上限 `10 MHz`，pyOCD 界面支持 `1–20 MHz` 自由切换）。
  - 完整实现 CMSIS-DAP 核心命令（含 `0x7F` 多命令打包）以及 **elaphureLink `0x88` FlashOS 私有加速引擎**（4 帧 TCP 滑动窗口流水线，实测无线写入可达 ~80–100 KB/s），并在烧录前自动处理 **Cortex-M7（如 STM32H7）的 D-Cache / I-Cache 刷新与 MPU 关闭**。
  - 支持闲置客户端自动抢占（空闲超 3 秒自动让出 TCP `3240`，烧录中自动保护防抢占）与快速 TCP KeepAlive 断线恢复。
- **双路独立高速无线串口（TCP 端口 `8080` / `8081`）**
  - 同时启用两个独立硬件串口（`UART1` 与 `UART0`），系统调试日志走内置 `USB_SERIAL_JTAG`，互不干扰。
  - 支持高达 **1.5 Mbps ~ 2.5 Mbps** 波特率，内置超大 RX 环形缓存（32 KB / 16 KB）及 RX 内部上拉电阻（拔线零乱码）。
  - **自适应 RFC2217 协议**：兼容原始 TCP 监控（Xshell / MobaXterm / SSCOM），同时支持虚拟串口（如 HW VSP3 开启 NVT）自动同步波特率、数据位、停止位和校验位，并自动保存至 NVS 掉电记忆。
- **内置网页控制台与扫描配网（HTTP 端口 `80`）**
  - 浏览器打开 `http://<设备IP>/` 即可随时切换两路串口波特率、一键硬件复位目标板（`nRESET`）。
  - 独立 `/wifi` 扫描配网页面自动扫描附近 2.4 GHz 热点（按信号强度排序去重），点击选择热点即可输入密码连接。
  - 连续 5 次连不上 Wi-Fi，或开机后 **长按板载 BOOT 键（`GPIO9`）3 秒**，自动开启配网热点 **`C3-DAPLink-Setup`**（密码 `12345678`，配网地址 `http://192.168.4.1/wifi`）。
- **现代化深色 WPF 桌面与托盘客户端（`espDapPc/C3DAPLinkTray.exe`）与修复版 Keil 驱动**
  - 纯原生 `.NET Framework 4.x` WPF + WinForms 单文件（约 170 KB），**100% 兼容 Windows 7 SP1 / Windows 10 / Windows 11**，零 WebView2 及第三方运行库依赖，支持 **6 国语言实时切换**（英文 / 简体中文 / 俄语 / 日语 / 德语 / 西语）。
  - **多设备管理与闲时在线心跳**：支持保存多台 ESP32-C3 设备并自定义别名、多网卡 **UDP（`3241`）局域网扫描**、仪表盘/托盘一键切换设备、顶部发光在线状态徽章，以及 3 秒闲时 UDP 心跳（拔掉 USB 4–6 秒内自动显示离线，插回自动恢复）。
  - **双工作模式无缝切换**：支持在 **Keil 模式 (`elaphureLink`)** 与 **pyOCD 模式 (`烧录 / 读取 / GDB :3333`)** 间一键切换，并提供手动 **`GDB :3333 [ON/OFF]`** 独立开关（默认关闭，闲时零轮询不刷屏）。
  - **动态硬件管脚重映射 & 万用 Keil 驱动安装器**：图形化实时读写 7 个 ESP32-C3 硬件管脚（NVS 掉电保存），内置静态编译零依赖修复版 `elaphureLink.dll` 一键安装（彻底移除 `Todo: Autodetect Reset Type` 与 `Todo: HW Chip Reset after flash load` 弹窗）。
- **离线脱机烧录器（4 MB Flash / 2.75 MB 专用存储分区）**
  - 通过自定义分区表 `partitions.csv` 在 ESP32-C3 SuperMini（`ESP32C3FN4` 4 MB）上划出 **2.75 MB** 脱机专用分区（`0x140000–0x400000`），存储自包含 `C3OF` 离线包（FlashOS 算法机器码 + 扇区/页表 + 空白页压缩固件 + 全包 CRC32 校验）。
  - 支持母片读出的完整 Bootloader+App `.bin`（打包时**自动跳过全 `0xFF` 空白页**节省空间并提速）以及 `.hex`/`.elf`/`.axf`，兼容任意 Keil 芯片包或 pyOCD 内置芯片，通过 Wi-Fi 一键上传（`POST /api/offline/upload`，上传时无需接目标板）。
  - **纯脱机一键烧录（免电脑、免 Wi-Fi）**：C3 接电源连上目标板 SWD，**短按板载 `BOOT` 键（`GPIO9`）** 即刻开始烧录（**长按 3 秒仍为配网热点**）。支持烧录前**自动解除已有 RDP Level 1**、烧录后**可选自动开启 RDP Level 1**，以及硬件 `under-reset` 兜底连接。
  - **板载蓝灯（`GPIO8`）状态指示**：短按触发后慢闪 1 秒 → 烧写过程每 250ms 规律闪烁 → **烧录成功常亮 / 烧录失败长灭**（状态锁定，直至下次触发）。
- **无线 `pyOCD` 烧录、读片克隆与 VS Code GDB 调试（`espDapPc/c3_pyocd.py`）**
  - **自动继承 Keil 芯片包（CMSIS-Pack）**：配置 Keil 根目录后自动解析 `TOOLS.INI`（`RTEPATH`），直接继承所有已安装的 DFP 芯片包（STM32 / AT32 / GD32 / MM32 / N32 / PY32 等）并自动列出目标 MCU（自动关闭 Pack 防兼容芯片拦截脚本，完美兼容国产替代芯片）。
  - **接入 ESP32-C3 `0x88` FlashOS 高速流式引擎**：支持直接调用 Keil `.FLM` 与内置算法通过 `0x88` 四帧并发流水线烧录（完美支持 STM32H743 双 Bank 自动切分），Erase 与 Program 进度条分离显示，支持 `1–20 MHz` SWD 频率调节。
  - **全功能烧录工具箱**：支持 `.hex` / `.elf` / `.axf` / `.bin`（`.bin` 可设起始地址保护 Bootloader）、**读取目标 Flash 导出为 `.hex`/`.bin`**、**`.bin` ↔ `.hex` 互转**、**一键克隆烧录到新板子**、**全片擦除（Chip Erase）** 以及 **全系列无线开启 / 解除读保护（RDP Level 1）**（支持 **STM32H7 / F4 / F2 / F7 / F1 / F0 / F3 / G4 / L4 / G0 / WB / WL** 及 GD32/APM32）。
  - **VS Code 无线断点调试**：打开仪表盘 `GDB :3333 [ON]` 即可配合 `Cortex-Debug` + `arm-none-eabi-gdb` 对 GCC `.elf` 或 Keil `.axf` 工程进行无线断点/单步调试（支持本地 ELF 代码缓存加速）。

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
| 状态指示灯 | `GPIO8` | SuperMini 板载蓝灯（联网：慢闪/常亮/快闪；脱机烧录：慢闪 1s → 250ms 闪烁 → 成功常亮 / 失败长灭） |
| 功能按键 | `GPIO9` | SuperMini 板载 BOOT 键（**短按 = 脱机一键烧录**；**长按 3 秒 = 强制开配网热点**） |

---

## 快速开始

### 1. 编译与烧录固件（ESP-IDF v5.x / v6.1）
```powershell
idf.py set-target esp32c3
idf.py build flash monitor
```
首次上电未配置 Wi-Fi 时，手机/电脑连接热点 **`C3-DAPLink-Setup`**（密码 `12345678`），浏览器打开 `http://192.168.4.1/wifi` 扫描选择你的 2.4 GHz Wi-Fi 即可。

### 2. 运行 PC 客户端（支持 Keil 模式与 pyOCD / VS Code GCC 模式）
1. 双击运行 `espDapPc/C3DAPLinkTray.exe`（双击右下角托盘图标打开现代化深色控制台）。
2. **Keil 模式**：关闭 Keil 后，在 **设置与驱动 → 一键安装 / 更新修复版 Keil 驱动**（或双击 `espDapPc/driver/Install_Keil_Driver.bat`）安装驱动，然后在 Keil `Options for Target → Debug` 中选择 **`elaphureLink Debugger`** 即可无线烧录与调试。
3. **pyOCD / GCC / 独立烧录模式**（需先 `pip install pyocd`）：切换至 **pyOCD 模式**，在 **烧录与读取** 页面选择继承的 Keil 芯片包、目标 MCU 与 SWD 频率（`1–20 MHz`），即可无线高速烧录 `.hex`/`.elf`/`.axf`/`.bin`、读取备份与克隆、全片擦除或无线开启/解除读保护；需要 VS Code 断点调试时，在仪表盘点开 **`GDB :3333 [ON]`** 即可。
4. **离线脱机烧录模式**：切到左侧 **📦 离线烧录** 页面，勾选（或取消）**自动开启读保护 (RDP Level 1)** 后点击 **打包并上传到 C3 Flash**。上传完成后拔掉电脑，C3 通电连上目标板 SWD，**短按 `BOOT` 键** 即可脱机一键烧录（开启读保护后给目标板断电再上电一次即可正常启动）。

### 3. 重新编译 PC 客户端（Windows 原生免装 Visual Studio，兼容 Win7–Win11）
```powershell
$wpf = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:espDapPc\esp32.ico /out:espDapPc\C3DAPLinkTray.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xaml.dll /r:"$wpf\PresentationFramework.dll" /r:"$wpf\PresentationCore.dll" /r:"$wpf\WindowsBase.dll" espDapPc\C3DAPLinkTray.cs espDapPc\MainWindow.cs
```

---

## 致谢
- 无线代理协议与 `0x88` FlashOS 加速协议兼容 [windowsair/elaphureLink](https://github.com/windowsair/elaphureLink)，灵感参考 [windowsair/wireless-esp8266-dap](https://github.com/windowsair/wireless-esp8266-dap)。
