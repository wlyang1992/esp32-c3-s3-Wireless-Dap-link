#pragma once

#include <stdint.h>
#include <stddef.h>
#include "esp_err.h"
#include "board_pins.h"

#define UART_BRIDGE_DEFAULT_BAUDRATE    921600
#define UART_BRIDGE_CH_COUNT            BOARD_UART_COUNT

typedef void (*uart_usb_rx_cb_t)(int ch_idx, const uint8_t *data, size_t len);

/**
 * @brief 初始化所有无线串口通道 (C3: 2路 8080/8081; S3: 4路 8080/8081/8082/8083)
 */
esp_err_t uart_bridge_init(uint16_t port1, uint16_t port2);

/**
 * @brief 动态修改指定通道串口波特率并保存到 NVS (ch: 0..UART_BRIDGE_CH_COUNT-1)
 */
esp_err_t uart_bridge_set_baudrate_ch(int ch, uint32_t baudrate);

/**
 * @brief 仅实时修改硬件串口波特率（不写 NVS Flash，适合 USB CDC 回调内零阻塞切换）
 */
esp_err_t uart_bridge_set_baudrate_runtime(int ch, uint32_t baudrate);

/**
 * @brief 获取指定通道当前波特率
 */
uint32_t uart_bridge_get_baudrate_ch(int ch);

/**
 * @brief USB CDC 收到 PC 下发数据时调用，直接写入目标串口 (ch: 0 或 1)
 */
void uart_bridge_usb_tx_from_pc(int ch_idx, const uint8_t *data, size_t len);

/**
 * @brief 注册 USB CDC 上行回调（目标串口收到数据时同时发往 USB CDC 与 TCP）
 */
void uart_bridge_set_usb_rx_cb(uart_usb_rx_cb_t cb);

static inline esp_err_t uart_bridge_set_baudrate(uint32_t baudrate) {
    return uart_bridge_set_baudrate_ch(0, baudrate);
}
static inline uint32_t uart_bridge_get_baudrate(void) {
    return uart_bridge_get_baudrate_ch(0);
}
