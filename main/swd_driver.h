#pragma once

#include <stdint.h>
#include <stdbool.h>
#include "esp_err.h"

// SWD ACK 返回值定义（符合 ARM SWD / CMSIS-DAP 规范）
#define SWD_ACK_OK          0x01
#define SWD_ACK_WAIT        0x02
#define SWD_ACK_FAULT       0x04
#define SWD_ACK_NO_TARGET   0x07

// 默认与最高 SWD 时钟频率
#define SWD_DEFAULT_CLOCK_HZ    4000000     // 4 MHz
#define SWD_MAX_CLOCK_HZ        20000000    // 20 MHz（通过硬件 SPI2 3-Wire 加速实现）

/**
 * @brief 初始化硬件 SPI2 (3-Wire 半双工模式) 与 nRESET 开漏引脚
 * @param clock_hz 初始 SWD 时钟频率（如 4000000 或 10000000）
 */
esp_err_t swd_init(uint32_t clock_hz);

/**
 * @brief 动态调整 SWD 时钟频率（100kHz ~ 10MHz）
 */
esp_err_t swd_set_clock(uint32_t clock_hz);

/**
 * @brief 获取当前 SWD 时钟频率 (Hz)
 */
uint32_t swd_get_clock(void);

/**
 * @brief 控制目标板 nRESET 引脚（开漏输出）
 * @param assert_reset true = 拉低复位目标板；false = 释放引脚（高阻，由目标板上拉）
 */
void swd_set_nreset(bool assert_reset);

/**
 * @brief 读取 nRESET 当前引脚电平
 */
bool swd_get_nreset(void);

/**
 * @brief 发送任意位数的原始序列（LSB First，用于 Line Reset、JTAG-to-SWD 等）
 */
void swd_write_bits(const uint8_t *data, uint32_t bit_count);

/**
 * @brief 读取任意位数的原始序列（LSB First）
 */
void swd_read_bits(uint8_t *data, uint32_t bit_count);

/**
 * @brief 执行一次标准 SWD 寄存器读写事务（第 4 阶段 CMSIS-DAP 直接调用此函数）
 * @param request  4位请求头 [0]=APnDP, [1]=RnW, [2]=A2, [3]=A3（与 CMSIS-DAP 协议一致）
 * @param data     写操作时传入要写的数据；读操作时输出读到的数据
 * @return 3-bit ACK (SWD_ACK_OK / SWD_ACK_WAIT / SWD_ACK_FAULT / SWD_ACK_NO_TARGET)
 */
uint8_t swd_transfer(uint8_t request, uint32_t *data);

/**
 * @brief 执行标准 SWD 握手（Line Reset + JTAG-to-SWD）并读取目标芯片 DPIDR (IDCODE)
 * @param idcode 输出 32-bit 芯片 IDCODE
 * @return true 表示成功识别到目标芯片
 */
bool swd_read_idcode(uint32_t *idcode);
