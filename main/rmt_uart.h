#pragma once

#include <stdint.h>
#include <stddef.h>
#include "driver/gpio.h"
#include "esp_err.h"
#include "freertos/FreeRTOS.h"

esp_err_t rmt_uart_init(gpio_num_t tx_pin, gpio_num_t rx_pin, uint32_t baudrate);
esp_err_t rmt_uart_set_baudrate(uint32_t baudrate);
int rmt_uart_write_bytes(const uint8_t *data, size_t len);
int rmt_uart_read_bytes(uint8_t *buf, size_t max_len, TickType_t timeout_ticks);
