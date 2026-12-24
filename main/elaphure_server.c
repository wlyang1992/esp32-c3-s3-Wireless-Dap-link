#include "elaphure_server.h"
#include "cmsis_dap.h"
#include "el_vendor.h"
#include "led_status.h"
#include "wifi_manager.h"

#include <string.h>
#include <errno.h>
#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "lwip/sockets.h"

static const char *TAG = "elaphure";

// elaphureLink 握手协议常量（大端网络字节序）
#define EL_LINK_IDENTIFIER      0x8A656C70U  // 0x8A + "elp"
#define EL_COMMAND_HANDSHAKE    0x00000000U
#define EL_DAP_VERSION          0x00010000U  // v1.0.0：完整支持 elaphureLink 0x88 Vendor 高速烧录加速！

// 给足够大的安全缓冲（远大于 DAP_PACKET_SIZE=1024）
#define EL_BUF_SIZE             2048

typedef struct __attribute__((packed)) {
    uint32_t identifier;
    uint32_t command;
    uint32_t version;
} el_handshake_pkt_t;

static uint16_t s_dap_port = 3240;
static uint8_t s_last_req[32];
static int s_last_req_len = 0;
static uint8_t s_last_resp[32];
static int s_last_resp_len = 0;

static int recv_exact(int sock, uint8_t *buf, int len)
{
    int received = 0;
    while (received < len) {
        int n = recv(sock, buf + received, len - received, 0);
        if (n <= 0) {
            return -1;
        }
        received += n;
    }
    return received;
}

static int send_all(int sock, const uint8_t *buf, int len)
{
    int sent = 0;
    while (sent < len) {
        int n = send(sock, buf + sent, len - sent, 0);
        if (n <= 0) {
            return -1;
        }
        sent += n;
    }
    return sent;
}

/**
 * @brief 按 CMSIS-DAP 协议精确从 TCP 流中读出 1 条完整命令（彻底解决 Wi-Fi TCP 拆包/粘包）
 * @return 读到的精确字节数，失败返回 -1
 */
static int recv_dap_command(int sock, uint8_t *buf, int max_len)
{
    if (max_len < 1) {
        return -1;
    }
    if (recv_exact(sock, buf, 1) != 1) {
        return -1;
    }

    uint8_t cmd = buf[0];
    int pos = 1;

    switch (cmd) {
    case 0x00: // DAP_Info: [cmd, id]
    case 0x02: // DAP_Connect: [cmd, port]
    case 0x13: // DAP_SWD_Configure: [cmd, cfg]
        if (pos + 1 > max_len || recv_exact(sock, buf + pos, 1) != 1) return -1;
        return pos + 1;

    case 0x01: // DAP_HostStatus: [cmd, type, status]
    case 0x09: // DAP_Delay: [cmd, us_lo, us_hi]
        if (pos + 2 > max_len || recv_exact(sock, buf + pos, 2) != 2) return -1;
        return pos + 2;

    case 0x03: // DAP_Disconnect
    case 0x07: // DAP_TransferAbort
    case 0x0A: // DAP_ResetTarget
        return pos;

    case 0x04: // DAP_TransferConfigure: [cmd, idle, retry(2), match_retry(2)]
    case 0x08: // DAP_WriteABORT: [cmd, idx, abort(4)]
        if (pos + 5 > max_len || recv_exact(sock, buf + pos, 5) != 5) return -1;
        return pos + 5;

    case 0x10: // DAP_SWJ_Pins: [cmd, out, sel, wait(4)]
        if (pos + 6 > max_len || recv_exact(sock, buf + pos, 6) != 6) return -1;
        return pos + 6;

    case 0x11: // DAP_SWJ_Clock: [cmd, clock(4)]
        if (pos + 4 > max_len || recv_exact(sock, buf + pos, 4) != 4) return -1;
        return pos + 4;

    case 0x12: { // DAP_SWJ_Sequence: [cmd, bit_count, data...]
        if (pos + 1 > max_len || recv_exact(sock, buf + pos, 1) != 1) return -1;
        uint32_t bits = buf[pos++];
        if (bits == 0) bits = 256;
        int bytes = (int)((bits + 7) / 8);
        if (pos + bytes > max_len || recv_exact(sock, buf + pos, bytes) != bytes) return -1;
        return pos + bytes;
    }

    case 0x05: { // DAP_Transfer: [cmd, idx, count, items...]
        if (pos + 2 > max_len || recv_exact(sock, buf + pos, 2) != 2) return -1;
        uint8_t count = buf[pos + 1];
        pos += 2;
        while (count--) {
            if (pos + 1 > max_len || recv_exact(sock, buf + pos, 1) != 1) return -1;
            uint8_t r = buf[pos++];
            bool has_word = ((r & 0x02) == 0) || ((r & 0x10) != 0) || ((r & 0x20) != 0);
            if (has_word) {
                if (pos + 4 > max_len || recv_exact(sock, buf + pos, 4) != 4) return -1;
                pos += 4;
            }
        }
        return pos;
    }

    case 0x06: { // DAP_TransferBlock: [cmd, idx, count(2), req, (words if write)]
        if (pos + 4 > max_len || recv_exact(sock, buf + pos, 4) != 4) return -1;
        uint16_t count = (uint16_t)buf[pos + 1] | ((uint16_t)buf[pos + 2] << 8);
        uint8_t r = buf[pos + 3];
        pos += 4;
        if ((r & 0x02) == 0 && count > 0) {
            int data_bytes = (int)count * 4;
            if (pos + data_bytes > max_len || recv_exact(sock, buf + pos, data_bytes) != data_bytes) {
                return -1;
            }
            pos += data_bytes;
        }
        return pos;
    }

    case 0x1D: { // DAP_SWD_Sequence: [cmd, seq_count, items...]
        if (pos + 1 > max_len || recv_exact(sock, buf + pos, 1) != 1) return -1;
        uint8_t seq_count = buf[pos++];
        while (seq_count--) {
            if (pos + 1 > max_len || recv_exact(sock, buf + pos, 1) != 1) return -1;
            uint8_t info = buf[pos++];
            if ((info & 0x80) == 0) {
                uint32_t bits = info & 0x3F;
                if (bits == 0) bits = 64;
                int bytes = (int)((bits + 7) / 8);
                if (pos + bytes > max_len || recv_exact(sock, buf + pos, bytes) != bytes) return -1;
                pos += bytes;
            }
        }
        return pos;
    }

    case 0x7E: // DAP_QueueCommands
    case 0x7F: { // DAP_ExecuteCommands: [cmd, num, sub_cmds...]
        if (pos + 1 > max_len || recv_exact(sock, buf + pos, 1) != 1) return -1;
        uint8_t num = buf[pos++];
        while (num--) {
            int sub_len = recv_dap_command(sock, buf + pos, max_len - pos);
            if (sub_len < 0) return -1;
            pos += sub_len;
        }
        return pos;
    }

    case EL_VENDOR_COMMAND_PREFIX: { // 0x88 elaphureLink 高速加速帧: [0x88, type, len_hi, len_lo, payload...]
        if (pos + 3 > max_len || recv_exact(sock, buf + pos, 3) != 3) return -1;
        uint16_t payload_len = ((uint16_t)buf[pos + 1] << 8) | buf[pos + 2];
        pos += 3;
        if (payload_len > EL_VENDOR_MAX_FRAME_SIZE - 4 || pos + payload_len > max_len) return -1;
        if (payload_len > 0 && recv_exact(sock, buf + pos, payload_len) != payload_len) return -1;
        return pos + payload_len;
    }

    default: {
        uint8_t drain[64] = {0};
        int drained = recv(sock, drain, sizeof(drain), MSG_DONTWAIT);
        ESP_LOGW(TAG, "=== 抓包 0x%02X (后续 %d 字节) ===", cmd, drained > 0 ? drained : 0);
        ESP_LOG_BUFFER_HEX_LEVEL(TAG, s_last_req, s_last_req_len > 32 ? 32 : s_last_req_len, ESP_LOG_WARN);
        ESP_LOG_BUFFER_HEX_LEVEL(TAG, s_last_resp, s_last_resp_len > 32 ? 32 : s_last_resp_len, ESP_LOG_WARN);
        if (drained > 0) {
            ESP_LOG_BUFFER_HEX_LEVEL(TAG, drain, drained > 32 ? 32 : drained, ESP_LOG_WARN);
        }
        return pos;
    }
    }
}

static void elaphure_server_task(void *arg)
{
    uint8_t *req_buf  = malloc(EL_BUF_SIZE);
    uint8_t *resp_buf = malloc(EL_BUF_SIZE);
    if (!req_buf || !resp_buf) {
        ESP_LOGE(TAG, "内存不足，无法分配 DAP 缓冲区!");
        free(req_buf);
        free(resp_buf);
        vTaskDelete(NULL);
        return;
    }

    while (!wifi_manager_is_connected()) {
        vTaskDelay(pdMS_TO_TICKS(200));
    }

    int listen_sock = socket(AF_INET, SOCK_STREAM, IPPROTO_IP);
    if (listen_sock < 0) {
        ESP_LOGE(TAG, "创建监听 Socket 失败: errno=%d", errno);
        goto cleanup;
    }

    int opt = 1;
    setsockopt(listen_sock, SOL_SOCKET, SO_REUSEADDR, &opt, sizeof(opt));

    struct sockaddr_in addr = {
        .sin_family = AF_INET,
        .sin_port = htons(s_dap_port),
        .sin_addr.s_addr = htonl(INADDR_ANY),
    };

    if (bind(listen_sock, (struct sockaddr *)&addr, sizeof(addr)) != 0 ||
        listen(listen_sock, 4) != 0) {
        ESP_LOGE(TAG, "绑定/监听端口 %u 失败: errno=%d", s_dap_port, errno);
        close(listen_sock);
        goto cleanup;
    }

    ESP_LOGI(TAG, "elaphureLink 无线 DAPLink 服务已就绪! 监听端口: %u", s_dap_port);

    while (1) {
        struct sockaddr_in client_addr;
        socklen_t addr_len = sizeof(client_addr);
        int sock = accept(listen_sock, (struct sockaddr *)&client_addr, &addr_len);
        if (sock < 0) {
            vTaskDelay(pdMS_TO_TICKS(50));
            continue;
        }

        // 关闭 Nagle 算法 + 快速 KeepAlive（闲时约 6 秒检测对端断电/休眠，防止留下僵尸连接）
        int nodelay = 1;
        setsockopt(sock, IPPROTO_TCP, TCP_NODELAY, &nodelay, sizeof(nodelay));
        int keepalive = 1, keepidle = 3, keepintvl = 1, keepcnt = 3;
        setsockopt(sock, SOL_SOCKET, SO_KEEPALIVE, &keepalive, sizeof(keepalive));
        setsockopt(sock, IPPROTO_TCP, TCP_KEEPIDLE, &keepidle, sizeof(keepidle));
        setsockopt(sock, IPPROTO_TCP, TCP_KEEPINTVL, &keepintvl, sizeof(keepintvl));
        setsockopt(sock, IPPROTO_TCP, TCP_KEEPCNT, &keepcnt, sizeof(keepcnt));

        char ip_str[16];
        inet_ntoa_r(client_addr.sin_addr, ip_str, sizeof(ip_str));
        ESP_LOGI(TAG, "elaphureLink 客户端连入: %s:%u", ip_str, ntohs(client_addr.sin_port));

        // 1. 接收并校验 12 字节握手包
        el_handshake_pkt_t hs_req;
        if (recv_exact(sock, (uint8_t *)&hs_req, sizeof(hs_req)) != sizeof(hs_req)) {
            ESP_LOGW(TAG, "握手接收失败，关闭连接");
            close(sock);
            continue;
        }

        if (ntohl(hs_req.identifier) != EL_LINK_IDENTIFIER ||
            ntohl(hs_req.command) != EL_COMMAND_HANDSHAKE) {
            ESP_LOGW(TAG, "无效的 elaphureLink 握手包 (id=0x%08lX, cmd=0x%08lX)",
                     (unsigned long)ntohl(hs_req.identifier),
                     (unsigned long)ntohl(hs_req.command));
            close(sock);
            continue;
        }

        el_handshake_pkt_t hs_resp = {
            .identifier = htonl(EL_LINK_IDENTIFIER),
            .command    = htonl(EL_COMMAND_HANDSHAKE),
            .version    = htonl(EL_DAP_VERSION),
        };
        if (send_all(sock, (const uint8_t *)&hs_resp, sizeof(hs_resp)) < 0) {
            close(sock);
            continue;
        }

        ESP_LOGI(TAG, "elaphureLink 握手成功! 开始无线 CMSIS-DAP 会话 (支持 Vendor 高速烧录)");
        el_vendor_reset();
        led_status_set(LED_STATE_ACTIVE);

        // 2. 主循环：精确收齐 1 条完整 CMSIS-DAP 或 0x88 Vendor 加速命令 -> 执行 -> 返回应答
        //    同时监听 listen_sock：若当前客户端空闲超过 3 秒（如托盘静默挂机），
        //    允许新客户端（如 c3_pyocd.py）无缝抢占；若正在烧录/调试中则拒绝抢占保护会话。
        uint32_t stat_pkts = 0, stat_bytes = 0, stat_max_len = 0;
        int64_t stat_swd_us = 0;
        int64_t stat_last_ts = esp_timer_get_time();
        int64_t last_cmd_us = esp_timer_get_time();

        while (1) {
            fd_set rfds;
            FD_ZERO(&rfds);
            FD_SET(sock, &rfds);
            FD_SET(listen_sock, &rfds);
            int max_fd = (sock > listen_sock) ? sock : listen_sock;
            int sel = select(max_fd + 1, &rfds, NULL, NULL, NULL);
            if (sel < 0) {
                break;
            }

            if (FD_ISSET(listen_sock, &rfds)) {
                bool is_busy = (esp_timer_get_time() - last_cmd_us) < 3000000LL;
                if (is_busy) {
                    int rej = accept(listen_sock, NULL, NULL);
                    if (rej >= 0) {
                        close(rej);
                    }
                } else {
                    ESP_LOGI(TAG, "当前客户端已空闲，无缝让出 3240 端口给新客户端");
                    break;
                }
            }

            if (!FD_ISSET(sock, &rfds)) {
                continue;
            }

            int len = recv_dap_command(sock, req_buf, EL_BUF_SIZE);
            if (len <= 0) {
                break;
            }
            last_cmd_us = esp_timer_get_time();
            int64_t t0 = esp_timer_get_time();
            uint32_t resp_len = (req_buf[0] == EL_VENDOR_COMMAND_PREFIX)
                                    ? el_vendor_execute(req_buf, resp_buf)
                                    : dap_execute_command(req_buf, resp_buf);
            stat_swd_us += (esp_timer_get_time() - t0);
            stat_pkts++;
            stat_bytes += (uint32_t)len;
            if ((uint32_t)len > stat_max_len) stat_max_len = (uint32_t)len;

            s_last_req_len = len > 32 ? 32 : len;
            memcpy(s_last_req, req_buf, s_last_req_len);
            s_last_resp_len = (int)(resp_len > 32 ? 32 : resp_len);
            memcpy(s_last_resp, resp_buf, s_last_resp_len);
            if (resp_len > 0) {
                if (send_all(sock, resp_buf, (int)resp_len) < 0) {
                    break;
                }
            }

            int64_t now = esp_timer_get_time();
            if (now - stat_last_ts >= 3000000 && stat_pkts > 20) {
                ESP_LOGI(TAG, "[3秒测速] 包数=%lu | 最大包长=%lu B | 总接收=%lu B | C3本地SWD耗时=%lld ms",
                         (unsigned long)stat_pkts, (unsigned long)stat_max_len,
                         (unsigned long)stat_bytes, (long long)(stat_swd_us / 1000));
                stat_pkts = 0; stat_bytes = 0; stat_max_len = 0; stat_swd_us = 0;
                stat_last_ts = now;
            }
        }

        ESP_LOGI(TAG, "elaphureLink 客户端已断开");
        shutdown(sock, SHUT_RDWR);
        close(sock);
        if (wifi_manager_is_connected()) {
            led_status_set(LED_STATE_CONNECTED);
        }
    }

cleanup:
    free(req_buf);
    free(resp_buf);
    vTaskDelete(NULL);
}

esp_err_t elaphure_server_init(uint16_t tcp_port)
{
    s_dap_port = tcp_port;
    dap_init();

    // 无线调试任务优先级设为 7（高于串口搬运的 6），保证 Keil 调试响应丝滑
    xTaskCreate(elaphure_server_task, "elaphure_dap", 4096, NULL, 7, NULL);
    return ESP_OK;
}
