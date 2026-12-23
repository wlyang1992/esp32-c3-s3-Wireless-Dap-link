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
} board_pin_cfg_t;

/**
 * @brief 从 NVS 加载管脚配置（无保存记录时使用 board_pins.h 默认值）
 */
void pin_config_init(void);

/**
 * @brief 获取当前生效的管脚配置
 */
const board_pin_cfg_t *pin_config_get(void);

/**
 * @brief 校验管脚配置是否合法（仅允许 SuperMini 安全 GPIO 且 7 脚互不冲突）
 */
bool pin_config_validate(const board_pin_cfg_t *cfg);

/**
 * @brief 校验并保存新管脚配置到 NVS（重启后生效）
 */
esp_err_t pin_config_save(const board_pin_cfg_t *cfg);
