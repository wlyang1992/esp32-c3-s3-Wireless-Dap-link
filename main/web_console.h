#pragma once

#include "esp_err.h"

/**
 * @brief 启动内置网页控制台 (HTTP 端口 80)
 *        浏览器访问 http://<C3_IP>/ 即可实时切换串口波特率、一键复位目标板、查看运行状态
 */
esp_err_t web_console_init(void);
