#pragma once

#include "driver/gpio.h"
#include "esp_err.h"
#include <stdbool.h>

typedef struct {
    gpio_num_t swd_nrst;
    gpio_num_t swd_clk;
    gpio_num_t swd_dio;
    gpio_num_t uart1_tx;
    gpio_num_t uart1_rx;
    gpio_num_t uart2_tx;
    gpio_num_t uart2_rx;
    gpio_num_t uart3_tx;
    gpio_num_t uart3_rx;
    gpio_num_t uart4_tx;
    gpio_num_t uart4_rx;
} board_pin_cfg_t;

void pin_config_init(void);
const board_pin_cfg_t *pin_config_get(void);
bool pin_config_validate(const board_pin_cfg_t *cfg);
esp_err_t pin_config_save(const board_pin_cfg_t *cfg);
