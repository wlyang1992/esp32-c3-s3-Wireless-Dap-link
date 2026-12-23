#pragma once

// 注意：ESP32-C3 仅支持 2.4GHz Wi-Fi，不支持 5GHz
#define WIFI_SSID           ""
#define WIFI_PASSWORD       ""

// 无线服务端口规划
#define DAP_TCP_PORT        3240    // elaphureLink 默认端口
#define UART_TCP_PORT       8080    // 第 1 路无线串口透传端口 (默认 IO4=TX, IO3=RX，可动态重映射)
#define UART2_TCP_PORT      8081    // 第 2 路无线串口透传端口 (默认 IO20=TX, IO21=RX，可动态重映射)
