#pragma once

#include <stdbool.h>
#include "esp_err.h"

/**
 * @brief 初始化 ESP32-S3 原生 USB-OTG 复合设备：
 *        - Interface 0: CMSIS-DAP v2 (WinUSB Vendor Bulk, MS OS 2.0 免驱)
 *        - Interface 1-2: USB CDC 虚拟串口 (自动桥接 UART1 并同步波特率)
 *        在 ESP32-C3 上自动为空实现。
 */
esp_err_t usb_dap_init(void);

/**
 * @brief 当前是否已通过 USB 挂载到 PC 主机
 */
bool usb_dap_is_mounted(void);
