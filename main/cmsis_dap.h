#pragma once

#include <stdint.h>
#include <stddef.h>

// CMSIS-DAP 单包最大长度（1400 字节紧贴以太网 TCP MSS 1460，最大化无线块烧录效率）
#define DAP_PACKET_SIZE         1400
#define DAP_PACKET_COUNT        8

/**
 * @brief 初始化 CMSIS-DAP 状态机
 */
void dap_init(void);

/**
 * @brief 执行一条 CMSIS-DAP 命令帧（支持 0x7F 多命令打包）
 * @param request  输入命令缓冲区
 * @param response 输出应答缓冲区（至少 DAP_PACKET_SIZE 字节）
 * @return 生成的应答字节长度
 */
uint32_t dap_execute_command(const uint8_t *request, uint8_t *response);
