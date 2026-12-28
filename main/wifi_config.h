#pragma once

// 注意：ESP32-C3 仅支持 2.4GHz Wi-Fi，不支持 5GHz
#define WIFI_SSID           ""
#define WIFI_PASSWORD       ""

// 无线服务端口规划
#define DAP_TCP_PORT        3240    // elaphureLink 默认端口
#define UART_TCP_PORT       8080    // 第 1 路无线串口透传端口 (C3: IO4/3, S3: IO13/12)
#define UART2_TCP_PORT      8081    // 第 2 路无线串口透传端口 (C3: IO20/21, S3: IO43/44)
#define UART3_TCP_PORT      8082    // 第 3 路无线串口透传端口 (仅 ESP32-S3: 默认 IO1/2)
#define UART4_TCP_PORT      8083    // 第 4 路 RMT 硬件串口端口 (仅 ESP32-S3: 默认 IO3/4, 最高 115200)
