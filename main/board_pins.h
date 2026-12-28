#pragma once

#include "driver/gpio.h"
#include "sdkconfig.h"

#if CONFIG_IDF_TARGET_ESP32S3
/*
 * ============================================================
 * ESP32-S3 SuperMini (747 V0.0.3, ESP32-S3FH4R2) 引脚映射表
 * ============================================================
 * 【供电/地一侧，从上到下与 ESP32-C3 SuperMini 物理位置完全对齐】
 * Pin 1: 5V   -> 电源
 * Pin 2: GND  -> 目标板 GND（共地）
 * Pin 3: 3V3  -> 3.3V 输出
 * Pin 4: IO13 -> 串口 1 TX（TCP :8080 & USB CDC 1，对应 C3 IO4）
 * Pin 5: IO12 -> 串口 1 RX（TCP :8080 & USB CDC 1，对应 C3 IO3）
 * Pin 6: IO11 -> 目标板 nRESET（开漏输出，对应 C3 IO2）
 * Pin 7: IO10 -> 目标板 SWCLK（对应 C3 IO1）
 * Pin 8: IO9  -> 目标板 SWDIO（对应 C3 IO0）
 * Pin 9: IO8  -> 保留不用（比 C3 多出的第 9 脚）
 *
 * 【对侧：第 2/3/4 路高速串口】
 * TX (IO43) -> 串口 2 TX（TCP :8081 & USB CDC 2）
 * RX (IO44) -> 串口 2 RX（TCP :8081 & USB CDC 2）
 * IO1       -> 串口 3 TX（TCP :8082，硬件 UART2）
 * IO2       -> 串口 3 RX（TCP :8082，硬件 UART2）
 * IO3       -> 串口 4 TX（TCP :8083，RMT 硬件串口，最高 115200 bps）
 * IO4       -> 串口 4 RX（TCP :8083，RMT 硬件串口，最高 115200 bps）
 * IO48      -> 板载 WS2812 RGB 状态灯
 * IO0       -> 板载 BOOT 键（短按脱机烧录，长按 3 秒配网）
 * ============================================================
 */
#define BOARD_CHIP_NAME         "esp32s3"
#define BOARD_UART_COUNT        4

#define PIN_TARGET_UART_TX      GPIO_NUM_13
#define PIN_TARGET_UART_RX      GPIO_NUM_12
#define PIN_NRESET              GPIO_NUM_11
#define PIN_SWCLK               GPIO_NUM_10
#define PIN_SWDIO               GPIO_NUM_9

#define PIN_TARGET_UART2_TX     GPIO_NUM_43
#define PIN_TARGET_UART2_RX     GPIO_NUM_44
#define PIN_TARGET_UART3_TX     GPIO_NUM_1
#define PIN_TARGET_UART3_RX     GPIO_NUM_2
#define PIN_TARGET_UART4_TX     GPIO_NUM_3
#define PIN_TARGET_UART4_RX     GPIO_NUM_4

#define PIN_STATUS_LED          GPIO_NUM_48
#define STATUS_LED_IS_WS2812    1
#define STATUS_LED_ACTIVE_LEVEL 1
#define PIN_BOOT_BUTTON_GPIO    GPIO_NUM_0

#else
/*
 * ============================================================
 * ESP32-C3 SuperMini 引脚映射表（保持 v1.x 100% 不变）
 * ============================================================
 */
#define BOARD_CHIP_NAME         "esp32c3"
#define BOARD_UART_COUNT        2

#define PIN_TARGET_UART_TX      GPIO_NUM_4
#define PIN_TARGET_UART_RX      GPIO_NUM_3
#define PIN_NRESET              GPIO_NUM_2
#define PIN_SWCLK               GPIO_NUM_1
#define PIN_SWDIO               GPIO_NUM_0

#define PIN_TARGET_UART2_TX     GPIO_NUM_20
#define PIN_TARGET_UART2_RX     GPIO_NUM_21
#define PIN_TARGET_UART3_TX     GPIO_NUM_NC
#define PIN_TARGET_UART3_RX     GPIO_NUM_NC
#define PIN_TARGET_UART4_TX     GPIO_NUM_NC
#define PIN_TARGET_UART4_RX     GPIO_NUM_NC

#define PIN_STATUS_LED          GPIO_NUM_8
#define STATUS_LED_IS_WS2812    0
#define STATUS_LED_ACTIVE_LEVEL 0
#define PIN_BOOT_BUTTON_GPIO    GPIO_NUM_9

#endif
