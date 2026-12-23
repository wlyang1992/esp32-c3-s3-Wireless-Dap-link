#include "cmsis_dap.h"
#include "swd_driver.h"
#include "led_status.h"

#include <string.h>
#include "esp_log.h"
#include "esp_rom_sys.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static const char *TAG = "cmsis_dap";

// CMSIS-DAP 命令 ID
#define ID_DAP_Info                 0x00
#define ID_DAP_HostStatus           0x01
#define ID_DAP_Connect              0x02
#define ID_DAP_Disconnect           0x03
#define ID_DAP_TransferConfigure    0x04
#define ID_DAP_Transfer             0x05
#define ID_DAP_TransferBlock        0x06
#define ID_DAP_TransferAbort        0x07
#define ID_DAP_WriteABORT           0x08
#define ID_DAP_Delay                0x09
#define ID_DAP_ResetTarget          0x0A
#define ID_DAP_SWJ_Pins             0x10
#define ID_DAP_SWJ_Clock            0x11
#define ID_DAP_SWJ_Sequence         0x12
#define ID_DAP_SWD_Configure        0x13
#define ID_DAP_SWD_Sequence         0x1D
#define ID_DAP_QueueCommands        0x7E
#define ID_DAP_ExecuteCommands      0x7F
#define ID_DAP_Invalid              0xFF

// DAP 应答状态
#define DAP_OK                      0x00
#define DAP_ERROR                   0xFF

// DAP_Info ID
#define DAP_ID_VENDOR               1
#define DAP_ID_PRODUCT              2
#define DAP_ID_SER_NUM              3
#define DAP_ID_FW_VER               4
#define DAP_ID_CAPABILITIES         0xF0
#define DAP_ID_PACKET_COUNT         0xFE
#define DAP_ID_PACKET_SIZE          0xFF

// DAP_Connect 端口
#define DAP_PORT_DEFAULT            0
#define DAP_PORT_SWD                1

// Transfer 请求位掩码
#define DAP_TRANSFER_APnDP          (1U << 0)
#define DAP_TRANSFER_RnW            (1U << 1)
#define DAP_TRANSFER_A2             (1U << 2)
#define DAP_TRANSFER_A3             (1U << 3)
#define DAP_TRANSFER_MATCH_VALUE    (1U << 4)
#define DAP_TRANSFER_MATCH_MASK     (1U << 5)

// Transfer 响应标志
#define DAP_TRANSFER_OK             (1U << 0)
#define DAP_TRANSFER_WAIT           (1U << 1)
#define DAP_TRANSFER_FAULT          (1U << 2)
#define DAP_TRANSFER_ERROR          (1U << 3)
#define DAP_TRANSFER_MISMATCH       (1U << 4)

// SWJ_Pins 位定义
#define DAP_SWJ_NRESET              (1U << 7)

// DP 寄存器 RDBUFF 读请求 (APnDP=0, RnW=1, A[3:2]=0b11 -> 0x0E)
#define SWD_REQ_DP_RDBUFF           0x0E

// 打包返回值：高 16 位 = 请求消耗字节数，低 16 位 = 应答生成字节数（ARM 官方标准做法）
#define DAP_RET(req_len, resp_len)  ((((uint32_t)(req_len)) << 16) | ((uint32_t)(resp_len) & 0xFFFFU))

static struct {
    uint8_t  idle_cycles;
    uint16_t retry_count;
    uint16_t match_retry;
    uint32_t match_mask;
    volatile bool abort;
} s_dap;

static inline uint16_t get_u16_le(const uint8_t *p)
{
    return (uint16_t)p[0] | ((uint16_t)p[1] << 8);
}

static inline uint32_t get_u32_le(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static inline void put_u16_le(uint8_t *p, uint16_t v)
{
    p[0] = (uint8_t)(v & 0xFF);
    p[1] = (uint8_t)((v >> 8) & 0xFF);
}

static inline void put_u32_le(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)(v & 0xFF);
    p[1] = (uint8_t)((v >> 8) & 0xFF);
    p[2] = (uint8_t)((v >> 16) & 0xFF);
    p[3] = (uint8_t)((v >> 24) & 0xFF);
}

void dap_init(void)
{
    memset(&s_dap, 0, sizeof(s_dap));
    s_dap.retry_count = 100;
    s_dap.match_retry = 100;
    s_dap.match_mask = 0xFFFFFFFF;
}

static uint8_t swd_transfer_retry(uint8_t req, uint32_t *data)
{
    uint32_t retry = s_dap.retry_count;
    uint32_t attempts = 0;
    uint8_t ack;
    do {
        ack = swd_transfer(req, data);
        if (ack == SWD_ACK_WAIT) {
            attempts++;
            // 高速 10MHz 下若芯片正在擦写 Flash，适当微秒退避避免瞬间耗光重试次数
            if (attempts > 4) {
                esp_rom_delay_us(50);
            }
        }
    } while ((ack == SWD_ACK_WAIT) && retry-- && !s_dap.abort);
    return ack;
}

// 处理 DAP_Info (0x00)
static uint32_t cmd_dap_info(const uint8_t *req, uint8_t *resp)
{
    uint8_t id = req[1];
    uint8_t *info = &resp[2];
    uint8_t len = 0;

    switch (id) {
    case DAP_ID_VENDOR: {
        const char *s = "ESP32-C3 DIY";
        len = (uint8_t)(strlen(s) + 1);
        memcpy(info, s, len);
        break;
    }
    case DAP_ID_PRODUCT: {
        const char *s = "ESP32-C3 Wireless DAPLink";
        len = (uint8_t)(strlen(s) + 1);
        memcpy(info, s, len);
        break;
    }
    case DAP_ID_SER_NUM: {
        const char *s = "C3DAP-0001";
        len = (uint8_t)(strlen(s) + 1);
        memcpy(info, s, len);
        break;
    }
    case DAP_ID_FW_VER: {
        const char *s = "2.0.0";
        len = (uint8_t)(strlen(s) + 1);
        memcpy(info, s, len);
        break;
    }
    case DAP_ID_CAPABILITIES:
        info[0] = 0x01; // Bit 0 = SWD 支持
        len = 1;
        break;
    case DAP_ID_PACKET_COUNT:
        info[0] = DAP_PACKET_COUNT;
        len = 1;
        break;
    case DAP_ID_PACKET_SIZE:
        put_u16_le(info, DAP_PACKET_SIZE);
        len = 2;
        break;
    default:
        len = 0;
        break;
    }

    resp[0] = ID_DAP_Info;
    resp[1] = len;
    return DAP_RET(2, 2 + len);
}

// 处理 DAP_Transfer (0x05)
static uint32_t cmd_dap_transfer(const uint8_t *req, uint8_t *resp)
{
    uint32_t req_count = req[2];
    const uint8_t *p_req = &req[3];
    uint8_t *p_resp = &resp[3];

    uint32_t resp_count = 0;
    uint8_t resp_value = 0;
    bool post_read = false;
    bool check_write = false;

    s_dap.abort = false;

    while (req_count > 0) {
        req_count--;
        uint8_t r = *p_req++;

        if (r & DAP_TRANSFER_RnW) {
            // ---------- 读操作 ----------
            if (post_read) {
                if ((r & (DAP_TRANSFER_APnDP | DAP_TRANSFER_MATCH_VALUE)) == DAP_TRANSFER_APnDP) {
                    uint32_t val = 0;
                    resp_value = swd_transfer_retry(r, &val);
                    if (resp_value != DAP_TRANSFER_OK) {
                        break;
                    }
                    put_u32_le(p_resp, val);
                    p_resp += 4;
                } else {
                    uint32_t val = 0;
                    resp_value = swd_transfer_retry(SWD_REQ_DP_RDBUFF, &val);
                    post_read = false;
                    if (resp_value != DAP_TRANSFER_OK) {
                        break;
                    }
                    put_u32_le(p_resp, val);
                    p_resp += 4;
                }
            }

            if (r & DAP_TRANSFER_MATCH_VALUE) {
                uint32_t match_val = get_u32_le(p_req);
                p_req += 4;
                uint32_t match_retry = s_dap.match_retry;

                if (r & DAP_TRANSFER_APnDP) {
                    resp_value = swd_transfer_retry(r, NULL);
                    if (resp_value != DAP_TRANSFER_OK) {
                        break;
                    }
                }
                uint32_t val = 0;
                do {
                    resp_value = swd_transfer_retry(r, &val);
                    if (resp_value != DAP_TRANSFER_OK) {
                        break;
                    }
                } while (((val & s_dap.match_mask) != match_val) && match_retry-- && !s_dap.abort);

                if ((val & s_dap.match_mask) != match_val) {
                    resp_value |= DAP_TRANSFER_MISMATCH;
                }
                if (resp_value != DAP_TRANSFER_OK) {
                    break;
                }
            } else {
                if (r & DAP_TRANSFER_APnDP) {
                    if (!post_read) {
                        resp_value = swd_transfer_retry(r, NULL);
                        if (resp_value != DAP_TRANSFER_OK) {
                            break;
                        }
                        post_read = true;
                    }
                } else {
                    uint32_t val = 0;
                    resp_value = swd_transfer_retry(r, &val);
                    if (resp_value != DAP_TRANSFER_OK) {
                        break;
                    }
                    put_u32_le(p_resp, val);
                    p_resp += 4;
                }
            }
            check_write = false;
        } else {
            // ---------- 写操作 ----------
            if (post_read) {
                uint32_t val = 0;
                resp_value = swd_transfer_retry(SWD_REQ_DP_RDBUFF, &val);
                post_read = false;
                if (resp_value != DAP_TRANSFER_OK) {
                    // 跳过当前写操作附带的 4 字节数据再退出
                    p_req += 4;
                    break;
                }
                put_u32_le(p_resp, val);
                p_resp += 4;
            }

            uint32_t val = get_u32_le(p_req);
            p_req += 4;

            if (r & DAP_TRANSFER_MATCH_MASK) {
                s_dap.match_mask = val;
                resp_value = DAP_TRANSFER_OK;
            } else {
                resp_value = swd_transfer_retry(r, &val);
                if (resp_value != DAP_TRANSFER_OK) {
                    break;
                }
                check_write = true;
            }
        }

        resp_count++;
        if (s_dap.abort) {
            break;
        }
    }

    // 如果中途出错提前退出，此时 req_count > 0，把剩余未处理的请求字节全部跳过，保证 0x7F 下一条子命令不错位！
    while (req_count > 0) {
        req_count--;
        uint8_t r = *p_req++;
        if (r & DAP_TRANSFER_RnW) {
            if (r & DAP_TRANSFER_MATCH_VALUE) {
                p_req += 4;
            }
        } else {
            p_req += 4;
        }
    }

    if (resp_value == DAP_TRANSFER_OK) {
        if (post_read) {
            uint32_t val = 0;
            resp_value = swd_transfer_retry(SWD_REQ_DP_RDBUFF, &val);
            if (resp_value == DAP_TRANSFER_OK) {
                put_u32_le(p_resp, val);
                p_resp += 4;
            }
        } else if (check_write) {
            resp_value = swd_transfer_retry(SWD_REQ_DP_RDBUFF, NULL);
        }
    }

    resp[0] = ID_DAP_Transfer;
    resp[1] = (uint8_t)resp_count;
    resp[2] = resp_value;
    return DAP_RET((uint32_t)(p_req - req), (uint32_t)(p_resp - resp));
}

// 处理 DAP_TransferBlock (0x06)
static uint32_t cmd_dap_transfer_block(const uint8_t *req, uint8_t *resp)
{
    uint32_t total_count = get_u16_le(&req[2]);
    uint32_t count = total_count;
    uint8_t r = req[4];
    const uint8_t *p_req = &req[5];
    uint8_t *p_resp = &resp[4];

    uint32_t req_len = (r & DAP_TRANSFER_RnW) ? 5U : (5U + total_count * 4U);
    uint32_t resp_count = 0;
    uint8_t resp_value = DAP_TRANSFER_OK;
    s_dap.abort = false;

    if (count == 0) {
        resp[0] = ID_DAP_TransferBlock;
        put_u16_le(&resp[1], 0);
        resp[3] = 0;
        return DAP_RET(5, 4);
    }

    if (r & DAP_TRANSFER_RnW) {
        if (r & DAP_TRANSFER_APnDP) {
            resp_value = swd_transfer_retry(r, NULL);
            if (resp_value != DAP_TRANSFER_OK) {
                goto end;
            }
        }
        while (count--) {
            uint32_t val = 0;
            uint8_t cur_req = ((count == 0) && (r & DAP_TRANSFER_APnDP)) ? SWD_REQ_DP_RDBUFF : r;
            resp_value = swd_transfer_retry(cur_req, &val);
            if (resp_value != DAP_TRANSFER_OK) {
                break;
            }
            put_u32_le(p_resp, val);
            p_resp += 4;
            resp_count++;
            if (s_dap.abort) {
                break;
            }
        }
    } else {
        while (count--) {
            uint32_t val = get_u32_le(p_req);
            p_req += 4;
            resp_value = swd_transfer_retry(r, &val);
            if (resp_value != DAP_TRANSFER_OK) {
                break;
            }
            resp_count++;
            if (s_dap.abort) {
                break;
            }
        }
        if (resp_value == DAP_TRANSFER_OK) {
            resp_value = swd_transfer_retry(SWD_REQ_DP_RDBUFF, NULL);
        }
    }

end:
    resp[0] = ID_DAP_TransferBlock;
    put_u16_le(&resp[1], (uint16_t)resp_count);
    resp[3] = resp_value;
    return DAP_RET(req_len, (uint32_t)(p_resp - resp));
}

// 处理 DAP_SWJ_Pins (0x10)
static uint32_t cmd_dap_swj_pins(const uint8_t *req, uint8_t *resp)
{
    uint8_t value  = req[1];
    uint8_t select = req[2];
    uint32_t wait  = get_u32_le(&req[3]);

    if (select & DAP_SWJ_NRESET) {
        swd_set_nreset((value & DAP_SWJ_NRESET) == 0);
    }

    if (wait > 0) {
        if (wait > 3000000) {
            wait = 3000000;
        }
        uint32_t waited = 0;
        while (waited < wait) {
            bool cur_rst = swd_get_nreset();
            if (!(select & DAP_SWJ_NRESET) || (cur_rst == ((value & DAP_SWJ_NRESET) != 0))) {
                break;
            }
            esp_rom_delay_us(100);
            waited += 100;
        }
    }

    uint8_t pin_state = 0;
    if (swd_get_nreset()) {
        pin_state |= DAP_SWJ_NRESET;
    }

    resp[0] = ID_DAP_SWJ_Pins;
    resp[1] = pin_state;
    return DAP_RET(7, 2);
}

// 执行单条命令，返回 (req_consumed << 16) | resp_len
static uint32_t dap_process_single(const uint8_t *request, uint8_t *response)
{
    uint8_t cmd = request[0];
    response[0] = cmd;

    switch (cmd) {
    case ID_DAP_Info:
        return cmd_dap_info(request, response);

    case ID_DAP_HostStatus:
        if (request[1] == 0) {
            led_status_set(request[2] ? LED_STATE_ACTIVE : LED_STATE_CONNECTED);
        }
        response[1] = DAP_OK;
        return DAP_RET(3, 2);

    case ID_DAP_Connect: {
        uint8_t port = request[1];
        if (port == DAP_PORT_DEFAULT || port == DAP_PORT_SWD) {
            // 预唤醒刚上电的目标芯片（从默认 JTAG 切入 SWD），彻底解决断电重启后首次 F8 报 No SW Device Found
            uint32_t dummy_id = 0;
            swd_read_idcode(&dummy_id);
            ESP_LOGI(TAG, "DAP_Connect: SWD 模式已连接 (ID=0x%08lX)", (unsigned long)dummy_id);
            response[1] = DAP_PORT_SWD;
        } else {
            response[1] = 0;
        }
        return DAP_RET(2, 2);
    }

    case ID_DAP_Disconnect:
        ESP_LOGI(TAG, "DAP_Disconnect");
        swd_set_nreset(false);
        led_status_set(LED_STATE_CONNECTED);
        response[1] = DAP_OK;
        return DAP_RET(1, 2);

    case ID_DAP_TransferConfigure:
        s_dap.idle_cycles = request[1];
        s_dap.retry_count = get_u16_le(&request[2]);
        s_dap.match_retry = get_u16_le(&request[4]);
        response[1] = DAP_OK;
        return DAP_RET(6, 2);

    case ID_DAP_Transfer:
        return cmd_dap_transfer(request, response);

    case ID_DAP_TransferBlock:
        return cmd_dap_transfer_block(request, response);

    case ID_DAP_TransferAbort:
        s_dap.abort = true;
        response[1] = DAP_OK;
        return DAP_RET(1, 2);

    case ID_DAP_WriteABORT: {
        uint32_t val = get_u32_le(&request[2]);
        swd_transfer(0x00, &val);
        response[1] = DAP_OK;
        return DAP_RET(6, 2);
    }

    case ID_DAP_Delay: {
        uint16_t delay_us = get_u16_le(&request[1]);
        if (delay_us >= 1000) {
            vTaskDelay(pdMS_TO_TICKS(delay_us / 1000));
            esp_rom_delay_us(delay_us % 1000);
        } else {
            esp_rom_delay_us(delay_us);
        }
        response[1] = DAP_OK;
        return DAP_RET(3, 2);
    }

    case ID_DAP_ResetTarget:
        swd_set_nreset(true);
        vTaskDelay(pdMS_TO_TICKS(20));
        swd_set_nreset(false);
        response[1] = DAP_OK;
        response[2] = 0;
        return DAP_RET(1, 3);

    case ID_DAP_SWJ_Pins:
        return cmd_dap_swj_pins(request, response);

    case ID_DAP_SWJ_Clock: {
        uint32_t clock = get_u32_le(&request[1]);
        if (clock == 0) {
            response[1] = DAP_ERROR;
        } else {
            swd_set_clock(clock);
            response[1] = DAP_OK;
        }
        return DAP_RET(5, 2);
    }

    case ID_DAP_SWJ_Sequence: {
        uint32_t count = request[1];
        if (count == 0) {
            count = 256;
        }
        uint32_t bytes = (count + 7) / 8;
        swd_write_bits(&request[2], count);
        response[1] = DAP_OK;
        return DAP_RET(2 + bytes, 2);
    }

    case ID_DAP_SWD_Configure:
        response[1] = DAP_OK;
        return DAP_RET(2, 2);

    case ID_DAP_SWD_Sequence: {
        uint8_t seq_count = request[1];
        const uint8_t *p_req = &request[2];
        uint8_t *p_resp = &response[2];

        while (seq_count--) {
            uint8_t info = *p_req++;
            uint32_t bits = info & 0x3F;
            if (bits == 0) {
                bits = 64;
            }
            uint32_t bytes = (bits + 7) / 8;
            if (info & 0x80) {
                swd_read_bits(p_resp, bits);
                p_resp += bytes;
            } else {
                swd_write_bits(p_req, bits);
                p_req += bytes;
            }
        }
        response[1] = DAP_OK;
        return DAP_RET((uint32_t)(p_req - request), (uint32_t)(p_resp - response));
    }

    default:
        ESP_LOGW(TAG, "收到未实现的 DAP 命令: 0x%02X", cmd);
        response[0] = ID_DAP_Invalid;
        return DAP_RET(1, 1);
    }
}

uint32_t dap_execute_command(const uint8_t *request, uint8_t *response)
{
    uint8_t cmd = request[0];

    // 支持 0x7F (ExecuteCommands) 和 0x7E (QueueCommands) 多命令打包执行
    if (cmd == ID_DAP_ExecuteCommands || cmd == ID_DAP_QueueCommands) {
        uint8_t num = request[1];
        const uint8_t *p_req = &request[2];
        uint8_t *p_resp = &response[2];
        uint8_t executed = 0;

        response[0] = cmd;
        while (num--) {
            uint32_t r = dap_process_single(p_req, p_resp);
            uint32_t req_used = r >> 16;
            uint32_t resp_used = r & 0xFFFFU;
            p_req += req_used;
            p_resp += resp_used;
            executed++;
        }
        response[1] = executed;
        return (uint32_t)(p_resp - response);
    }

    return dap_process_single(request, response) & 0xFFFFU;
}
