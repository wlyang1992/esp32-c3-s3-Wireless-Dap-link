#pragma once

#include <stdint.h>
#include <stdbool.h>

#define EL_VENDOR_COMMAND_PREFIX        0x88
#define EL_VENDOR_MAX_FRAME_SIZE        1500

/**
 * @brief 重置 Vendor 加速引擎上下文（新客户端连接/断开时调用）
 */
void el_vendor_reset(void);

/**
 * @brief 查询当前是否处于 Vendor Scope 加速区间内
 */
bool el_vendor_is_in_scope(void);

/**
 * @brief 执行一条 0x88 开头的 elaphureLink Vendor Command
 * @param request  完整请求帧（request[0] == 0x88）
 * @param response 应答输出缓冲（至少 EL_VENDOR_MAX_FRAME_SIZE 字节）
 * @return 应答字节长度
 */
uint32_t el_vendor_execute(const uint8_t *request, uint8_t *response);
