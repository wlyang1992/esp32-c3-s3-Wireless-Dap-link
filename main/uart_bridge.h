#pragma once

#include <stdint.h>
#include "esp_err.h"

// 出厂默认串口波特率（支持网页/托盘实时修改并保存到 NVS 掉电记忆，最高 1500000+）
#define UART_BRIDGE_DEFAULT_BAUDRATE    921600
#define UART_BRIDGE_CH_COUNT            2

/**
 * @brief 初始化两路独立硬件串口 (UART1->port1, UART0->port2) 并启动 TCP 透传服务
 * @param port1 第 1 路串口 TCP 端口 (如 8080)
 * @param port2 第 2 路串口 TCP 端口 (如 8081)
 */
esp_err_t uart_bridge_init(uint16_t port1, uint16_t port2);

/**
 * @brief 动态修改指定通道串口波特率并保存到 NVS (ch: 0=串口1, 1=串口2)
 */
esp_err_t uart_bridge_set_baudrate_ch(int ch, uint32_t baudrate);

/**
 * @brief 获取指定通道当前波特率 (ch: 0=串口1, 1=串口2)
 */
uint32_t uart_bridge_get_baudrate_ch(int ch);

// 兼容旧接口（默认操作串口 1）
static inline esp_err_t uart_bridge_set_baudrate(uint32_t baudrate) {
    return uart_bridge_set_baudrate_ch(0, baudrate);
}
static inline uint32_t uart_bridge_get_baudrate(void) {
    return uart_bridge_get_baudrate_ch(0);
}
