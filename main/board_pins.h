#pragma once

#include "driver/gpio.h"

/*
 * ============================================================
 * ESP32-C3 SuperMini 引脚映射表
 * ============================================================
 * 【左侧 8P 满插】
 * Pin 1: 5V   -> 备用电源（或 4.4V~5V 供电输入）
 * Pin 2: GND  -> 目标板 GND（共地）
 * Pin 3: 3.3V -> 备用电源
 * Pin 4: IO4  -> 串口 1 TX（接目标板 RX，端口 8080）
 * Pin 5: IO3  -> 串口 1 RX（接目标板 TX，端口 8080）
 * Pin 6: IO2  -> 目标板 nRESET（开漏输出）
 * Pin 7: IO1  -> 目标板 SWCLK
 * Pin 8: IO0  -> 目标板 SWDIO
 *
 * 【右侧扩展：第 2 路无线串口】
 * IO20 -> 串口 2 TX（接目标板 RX，端口 8081）
 * IO21 -> 串口 2 RX（接目标板 TX，端口 8081）
 * IO8  -> 板载蓝色状态 LED
 * ============================================================
 */

// 第 1 路无线串口监控（UART1，TCP 端口 8080）
#define PIN_TARGET_UART_TX   GPIO_NUM_4
#define PIN_TARGET_UART_RX   GPIO_NUM_3

// SWD 调试接口（SPI2 硬件加速）
#define PIN_NRESET           GPIO_NUM_2
#define PIN_SWCLK            GPIO_NUM_1
#define PIN_SWDIO            GPIO_NUM_0

// 第 2 路无线串口监控（UART0，TCP 端口 8081）
#define PIN_TARGET_UART2_TX  GPIO_NUM_20
#define PIN_TARGET_UART2_RX  GPIO_NUM_21

// SuperMini 板载蓝色 LED（低电平点亮）
#define PIN_STATUS_LED       GPIO_NUM_8
#define STATUS_LED_ACTIVE_LEVEL 0
