#pragma once

#include <stdint.h>
#include "esp_err.h"

/**
 * @brief 启动 elaphureLink 无线调试服务（TCP 监听，默认端口 3240）
 *        PC 端运行 elaphureLink.Wpf 即可在 Keil / OpenOCD 中直接无线调试
 */
esp_err_t elaphure_server_init(uint16_t tcp_port);
