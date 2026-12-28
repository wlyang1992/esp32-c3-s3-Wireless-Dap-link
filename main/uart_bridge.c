#include "uart_bridge.h"
#include "board_pins.h"
#include "pin_config.h"
#include "led_status.h"
#include "wifi_manager.h"
#if CONFIG_IDF_TARGET_ESP32S3
#include "rmt_uart.h"
#endif

#include <string.h>
#include <errno.h>
#include "esp_log.h"
#include "nvs.h"
#include "driver/uart.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "lwip/sockets.h"

static const char *TAG = "uart_bridge";

#define TCP_CHUNK_SIZE          1460

// Telnet / RFC2217 协议常量
#define TELNET_IAC              0xFF
#define TELNET_WILL             0xFB
#define TELNET_WONT             0xFC
#define TELNET_DO               0xFD
#define TELNET_DONT             0xFE
#define TELNET_SB               0xFA
#define TELNET_SE               0xF0
#define OPT_COM_PORT            0x2C    // RFC2217 (44)

// RFC2217 子命令（客户端 -> 服务端）
#define RFC_SET_BAUDRATE        0x01
#define RFC_SET_DATASIZE        0x02
#define RFC_SET_PARITY          0x03
#define RFC_SET_STOPSIZE        0x04
#define RFC_SET_CONTROL         0x05
#define RFC_PURGE_DATA          0x0C

typedef enum {
    TEL_STATE_DATA = 0,
    TEL_STATE_IAC,
    TEL_STATE_OPT,      // 等待 WILL/WONT/DO/DONT 后的选项字节
    TEL_STATE_SB,       // 正在接收子协商负载
    TEL_STATE_SB_IAC,   // 子协商内遇到 0xFF（可能是 FF FF 转义或 FF F0 结束）
} telnet_state_t;

typedef struct {
    int id;                     // 0=串口1, 1=串口2, 2=串口3(S3), 3=串口4(S3 RMT)
    uart_port_t uart_num;
    bool is_rmt;
    gpio_num_t tx_pin;
    gpio_num_t rx_pin;
    int rx_buf_size;
    int tx_buf_size;
    uint16_t tcp_port;
    const char *nvs_key;
    uint32_t baudrate;
    volatile int client_sock;
    // RFC2217 自适应状态（普通 TCP 连接保持 false，收到 RFC2217 协商自动激活）
    volatile bool rfc2217_active;
    telnet_state_t tel_state;
    uint8_t tel_cmd;
    uint8_t sb_buf[32];
    int sb_len;
} uart_ch_t;

static uart_usb_rx_cb_t s_usb_rx_cb = NULL;

static uart_ch_t s_ch[UART_BRIDGE_CH_COUNT] = {
    {
        .id = 0,
        .uart_num = UART_NUM_1,
        .is_rmt = false,
        .tx_pin = PIN_TARGET_UART_TX,
        .rx_pin = PIN_TARGET_UART_RX,
        .rx_buf_size = 32 * 1024,
        .tx_buf_size = 4 * 1024,
        .tcp_port = 8080,
        .nvs_key = "uart_baud",
        .baudrate = UART_BRIDGE_DEFAULT_BAUDRATE,
        .client_sock = -1,
    },
    {
        .id = 1,
        .uart_num = UART_NUM_0,
        .is_rmt = false,
        .tx_pin = PIN_TARGET_UART2_TX,
        .rx_pin = PIN_TARGET_UART2_RX,
        .rx_buf_size = 16 * 1024,
        .tx_buf_size = 2 * 1024,
        .tcp_port = 8081,
        .nvs_key = "uart2_baud",
        .baudrate = UART_BRIDGE_DEFAULT_BAUDRATE,
        .client_sock = -1,
    },
#if CONFIG_IDF_TARGET_ESP32S3
    {
        .id = 2,
        .uart_num = UART_NUM_2,
        .is_rmt = false,
        .tx_pin = PIN_TARGET_UART3_TX,
        .rx_pin = PIN_TARGET_UART3_RX,
        .rx_buf_size = 16 * 1024,
        .tx_buf_size = 2 * 1024,
        .tcp_port = 8082,
        .nvs_key = "uart3_baud",
        .baudrate = UART_BRIDGE_DEFAULT_BAUDRATE,
        .client_sock = -1,
    },
    {
        .id = 3,
        .uart_num = UART_NUM_MAX,
        .is_rmt = true,
        .tx_pin = PIN_TARGET_UART4_TX,
        .rx_pin = PIN_TARGET_UART4_RX,
        .rx_buf_size = 4 * 1024,
        .tx_buf_size = 1024,
        .tcp_port = 8083,
        .nvs_key = "uart4_baud",
        .baudrate = 115200,
        .client_sock = -1,
    },
#endif
};

static void update_led_for_uarts(void)
{
    bool any_conn = false;
    for (int i = 0; i < UART_BRIDGE_CH_COUNT; i++) {
        if (s_ch[i].client_sock >= 0) { any_conn = true; break; }
    }
    if (any_conn) {
        led_status_set(LED_STATE_ACTIVE);
    } else if (wifi_manager_is_connected()) {
        led_status_set(LED_STATE_CONNECTED);
    }
}

static void close_client_socket(uart_ch_t *ch)
{
    int sock = ch->client_sock;
    if (sock >= 0) {
        ch->client_sock = -1;
        ch->rfc2217_active = false;
        ch->tel_state = TEL_STATE_DATA;
        ch->sb_len = 0;
        shutdown(sock, SHUT_RDWR);
        close(sock);
        update_led_for_uarts();
        ESP_LOGI(TAG, "[串口%d] TCP 客户端已断开 (端口 %u)", ch->id + 1, ch->tcp_port);
    }
}

static int tcp_send_all(int sock, const uint8_t *buf, int len)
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
 * @brief 发送 RFC2217 子协商应答（自动转义负载里的 0xFF）
 */
static void rfc2217_send_sb_resp(int sock, uint8_t sub_cmd, const uint8_t *payload, int plen)
{
    uint8_t out[48];
    int pos = 0;
    out[pos++] = TELNET_IAC;
    out[pos++] = TELNET_SB;
    out[pos++] = OPT_COM_PORT;
    out[pos++] = (uint8_t)(sub_cmd + 100); // RFC2217 规范：服务端应答 = 客户端命令 + 100
    for (int i = 0; i < plen && pos < (int)sizeof(out) - 4; i++) {
        out[pos++] = payload[i];
        if (payload[i] == TELNET_IAC) {
            out[pos++] = TELNET_IAC; // 0xFF 双写转义
        }
    }
    out[pos++] = TELNET_IAC;
    out[pos++] = TELNET_SE;
    tcp_send_all(sock, out, pos);
}

/**
 * @brief 处理收到的完整 RFC2217 子协商帧（设置波特率、数据位、停止位、校验位等）
 */
static void handle_rfc2217_sb(uart_ch_t *ch, int sock)
{
    if (ch->sb_len < 2 || ch->sb_buf[0] != OPT_COM_PORT) {
        return;
    }
    ch->rfc2217_active = true;
    uint8_t cmd = ch->sb_buf[1];
    const uint8_t *arg = &ch->sb_buf[2];
    int arg_len = ch->sb_len - 2;

    switch (cmd) {
    case RFC_SET_BAUDRATE:
        if (arg_len >= 4) {
            uint32_t baud = ((uint32_t)arg[0] << 24) | ((uint32_t)arg[1] << 16) |
                            ((uint32_t)arg[2] << 8)  | (uint32_t)arg[3];
            if (baud >= 9600 && baud <= 2000000) {
                uart_bridge_set_baudrate_ch(ch->id, baud);
            }
            uint32_t cur = ch->baudrate;
            uint8_t resp[4] = {
                (uint8_t)(cur >> 24), (uint8_t)(cur >> 16),
                (uint8_t)(cur >> 8),  (uint8_t)(cur & 0xFF)
            };
            rfc2217_send_sb_resp(sock, RFC_SET_BAUDRATE, resp, 4);
        }
        break;

    case RFC_SET_DATASIZE: {
        uint8_t bits = (arg_len >= 1 && arg[0] >= 5 && arg[0] <= 8) ? arg[0] : 8;
        uart_word_length_t wl = UART_DATA_8_BITS;
        if (bits == 5) wl = UART_DATA_5_BITS;
        else if (bits == 6) wl = UART_DATA_6_BITS;
        else if (bits == 7) wl = UART_DATA_7_BITS;
        uart_set_word_length(ch->uart_num, wl);
        rfc2217_send_sb_resp(sock, RFC_SET_DATASIZE, &bits, 1);
        break;
    }

    case RFC_SET_PARITY: {
        uint8_t p = (arg_len >= 1 && arg[0] != 0) ? arg[0] : 1; // 1=NONE, 2=ODD, 3=EVEN
        uart_parity_t par = UART_PARITY_DISABLE;
        if (p == 2) par = UART_PARITY_ODD;
        else if (p == 3) par = UART_PARITY_EVEN;
        uart_set_parity(ch->uart_num, par);
        rfc2217_send_sb_resp(sock, RFC_SET_PARITY, &p, 1);
        break;
    }

    case RFC_SET_STOPSIZE: {
        uint8_t s = (arg_len >= 1 && arg[0] != 0) ? arg[0] : 1; // 1=1bit, 2=2bit, 3=1.5bit
        uart_stop_bits_t sb = UART_STOP_BITS_1;
        if (s == 2) sb = UART_STOP_BITS_2;
        else if (s == 3) sb = UART_STOP_BITS_1_5;
        uart_set_stop_bits(ch->uart_num, sb);
        rfc2217_send_sb_resp(sock, RFC_SET_STOPSIZE, &s, 1);
        break;
    }

    case RFC_SET_CONTROL: {
        uint8_t ctrl = (arg_len >= 1) ? arg[0] : 1;
        rfc2217_send_sb_resp(sock, RFC_SET_CONTROL, &ctrl, 1);
        break;
    }

    case RFC_PURGE_DATA: {
        uint8_t mask = (arg_len >= 1) ? arg[0] : 3;
        if (mask == 1 || mask == 3) {
            uart_flush_input(ch->uart_num);
        }
        rfc2217_send_sb_resp(sock, RFC_PURGE_DATA, &mask, 1);
        break;
    }

    default:
        if (arg_len >= 0) {
            rfc2217_send_sb_resp(sock, cmd, arg, arg_len > 8 ? 8 : arg_len);
        }
        break;
    }
}

/**
 * @brief 处理 TCP -> UART 数据：自动剥离 RFC2217/Telnet 控制帧，纯 TCP 字节原样透传
 */
static void process_tcp_to_uart(uart_ch_t *ch, int sock, const uint8_t *in_buf, int len, uint8_t *out_buf)
{
    int out_len = 0;

    for (int i = 0; i < len; i++) {
        uint8_t b = in_buf[i];
        switch (ch->tel_state) {
        case TEL_STATE_DATA:
            if (b == TELNET_IAC) {
                ch->tel_state = TEL_STATE_IAC;
            } else {
                out_buf[out_len++] = b;
            }
            break;

        case TEL_STATE_IAC:
            if (b == TELNET_IAC) {
                // FF FF -> 还原为 1 个普通 0xFF 字节发给串口
                out_buf[out_len++] = TELNET_IAC;
                ch->tel_state = TEL_STATE_DATA;
            } else if (b == TELNET_WILL || b == TELNET_WONT || b == TELNET_DO || b == TELNET_DONT) {
                ch->tel_cmd = b;
                ch->tel_state = TEL_STATE_OPT;
            } else if (b == TELNET_SB) {
                ch->sb_len = 0;
                ch->tel_state = TEL_STATE_SB;
            } else {
                // 如果不是标准 Telnet 命令（纯 TCP 二进制流偶发 0xFF），原样补发两个字节，完美兼容纯 TCP！
                if (!ch->rfc2217_active) {
                    out_buf[out_len++] = TELNET_IAC;
                    out_buf[out_len++] = b;
                }
                ch->tel_state = TEL_STATE_DATA;
            }
            break;

        case TEL_STATE_OPT: {
            if (b == OPT_COM_PORT) {
                ch->rfc2217_active = true;
                uint8_t reply[3] = {
                    TELNET_IAC,
                    (ch->tel_cmd == TELNET_DO) ? TELNET_WILL : TELNET_DO,
                    OPT_COM_PORT
                };
                tcp_send_all(sock, reply, 3);
                ESP_LOGI(TAG, "[串口%d] 检测到虚拟串口 RFC2217 协议，已启用自动同步波特率!", ch->id + 1);
            } else if (ch->tel_cmd == TELNET_DO) {
                // 确认二进制传输 (0x00)、远端回显 (0x01，防止 MobaXterm Telnet 触发双倍回显)、SGA (0x03)
                uint8_t reply[3] = {
                    TELNET_IAC,
                    (b == 0x00 || b == 0x01 || b == 0x03) ? TELNET_WILL : TELNET_WONT,
                    b
                };
                tcp_send_all(sock, reply, 3);
            } else if (ch->tel_cmd == TELNET_WILL) {
                uint8_t reply[3] = {
                    TELNET_IAC,
                    (b == 0x00 || b == 0x03) ? TELNET_DO : TELNET_DONT,
                    b
                };
                tcp_send_all(sock, reply, 3);
            }
            ch->tel_state = TEL_STATE_DATA;
            break;
        }

        case TEL_STATE_SB:
            if (b == TELNET_IAC) {
                ch->tel_state = TEL_STATE_SB_IAC;
            } else if (ch->sb_len < (int)sizeof(ch->sb_buf)) {
                ch->sb_buf[ch->sb_len++] = b;
            }
            break;

        case TEL_STATE_SB_IAC:
            if (b == TELNET_IAC) {
                if (ch->sb_len < (int)sizeof(ch->sb_buf)) {
                    ch->sb_buf[ch->sb_len++] = TELNET_IAC;
                }
                ch->tel_state = TEL_STATE_SB;
            } else if (b == TELNET_SE) {
                handle_rfc2217_sb(ch, sock);
                ch->tel_state = TEL_STATE_DATA;
            } else {
                ch->tel_state = TEL_STATE_DATA;
            }
            break;
        }
    }

    if (out_len > 0) {
#if CONFIG_IDF_TARGET_ESP32S3
        if (ch->is_rmt) rmt_uart_write_bytes(out_buf, out_len);
        else            uart_write_bytes(ch->uart_num, out_buf, out_len);
#else
        uart_write_bytes(ch->uart_num, out_buf, out_len);
#endif
    }
}

static void uart_rx_to_tcp_task(void *arg)
{
    uart_ch_t *ch = (uart_ch_t *)arg;
    uint8_t *rx_buf = malloc(TCP_CHUNK_SIZE);
    uint8_t *esc_buf = malloc(TCP_CHUNK_SIZE * 2);
    if (!rx_buf || !esc_buf) {
        ESP_LOGE(TAG, "[串口%d] 无法分配接收缓冲区!", ch->id + 1);
        free(rx_buf);
        free(esc_buf);
        vTaskDelete(NULL);
        return;
    }

    while (1) {
        int len;
#if CONFIG_IDF_TARGET_ESP32S3
        if (ch->is_rmt) len = rmt_uart_read_bytes(rx_buf, TCP_CHUNK_SIZE, pdMS_TO_TICKS(5));
        else            len = uart_read_bytes(ch->uart_num, rx_buf, TCP_CHUNK_SIZE, pdMS_TO_TICKS(2));
#else
        len = uart_read_bytes(ch->uart_num, rx_buf, TCP_CHUNK_SIZE, pdMS_TO_TICKS(2));
#endif
        if (len <= 0) {
            continue;
        }
        // S3 USB CDC 同步转发（UART1 -> CDC0, UART2 -> CDC1）
        if (s_usb_rx_cb && ch->id < 2) {
            s_usb_rx_cb(ch->id, rx_buf, (size_t)len);
        }
        int sock = ch->client_sock;
        if (sock >= 0) {
            int res;
            if (ch->rfc2217_active) {
                // RFC2217 模式下，把串口收到的 0xFF 转义为 FF FF，防止被虚拟串口误当成控制帧
                int out_len = 0;
                for (int i = 0; i < len; i++) {
                    esc_buf[out_len++] = rx_buf[i];
                    if (rx_buf[i] == TELNET_IAC) {
                        esc_buf[out_len++] = TELNET_IAC;
                    }
                }
                res = tcp_send_all(sock, esc_buf, out_len);
            } else {
                // 普通 TCP 监控模式：零开销 100% 原始字节透传
                res = tcp_send_all(sock, rx_buf, len);
            }
            if (res < 0) {
                ESP_LOGW(TAG, "[串口%d] TCP 发送失败 (errno=%d)，断开客户端", ch->id + 1, errno);
                close_client_socket(ch);
            }
        }
    }
}

static void tcp_server_to_uart_task(void *arg)
{
    uart_ch_t *ch = (uart_ch_t *)arg;
    uint8_t *in_buf = malloc(TCP_CHUNK_SIZE);
    uint8_t *out_buf = malloc(TCP_CHUNK_SIZE + 8);
    if (!in_buf || !out_buf) {
        ESP_LOGE(TAG, "[串口%d] 无法分配发送缓冲区!", ch->id + 1);
        free(in_buf);
        free(out_buf);
        vTaskDelete(NULL);
        return;
    }

    while (!wifi_manager_is_connected()) {
        vTaskDelay(pdMS_TO_TICKS(200));
    }

    int listen_sock = socket(AF_INET, SOCK_STREAM, IPPROTO_IP);
    if (listen_sock < 0) {
        ESP_LOGE(TAG, "[串口%d] 创建监听 Socket 失败: errno=%d", ch->id + 1, errno);
        free(in_buf);
        free(out_buf);
        vTaskDelete(NULL);
        return;
    }

    int opt = 1;
    setsockopt(listen_sock, SOL_SOCKET, SO_REUSEADDR, &opt, sizeof(opt));

    struct sockaddr_in addr = {
        .sin_family = AF_INET,
        .sin_port = htons(ch->tcp_port),
        .sin_addr.s_addr = htonl(INADDR_ANY),
    };

    if (bind(listen_sock, (struct sockaddr *)&addr, sizeof(addr)) != 0 ||
        listen(listen_sock, 2) != 0) {
        ESP_LOGE(TAG, "[串口%d] 绑定/监听端口 %u 失败: errno=%d", ch->id + 1, ch->tcp_port, errno);
        close(listen_sock);
        free(in_buf);
        free(out_buf);
        vTaskDelete(NULL);
        return;
    }

    ESP_LOGI(TAG, "[串口%d] TCP/RFC2217 服务已就绪! 端口: %u | TX=%d RX=%d | 波特率: %lu bps",
             ch->id + 1, ch->tcp_port, ch->tx_pin, ch->rx_pin, (unsigned long)ch->baudrate);

    while (1) {
        struct sockaddr_in client_addr;
        socklen_t addr_len = sizeof(client_addr);
        int client_sock = accept(listen_sock, (struct sockaddr *)&client_addr, &addr_len);
        if (client_sock < 0) {
            vTaskDelay(pdMS_TO_TICKS(50));
            continue;
        }

        close_client_socket(ch);

        int nodelay = 1;
        setsockopt(client_sock, IPPROTO_TCP, TCP_NODELAY, &nodelay, sizeof(nodelay));
        int keepalive = 1, keepidle = 5, keepintvl = 2, keepcnt = 3;
        setsockopt(client_sock, SOL_SOCKET, SO_KEEPALIVE, &keepalive, sizeof(keepalive));
        setsockopt(client_sock, IPPROTO_TCP, TCP_KEEPIDLE, &keepidle, sizeof(keepidle));
        setsockopt(client_sock, IPPROTO_TCP, TCP_KEEPINTVL, &keepintvl, sizeof(keepintvl));
        setsockopt(client_sock, IPPROTO_TCP, TCP_KEEPCNT, &keepcnt, sizeof(keepcnt));

        ch->rfc2217_active = false;
        ch->tel_state = TEL_STATE_DATA;
        ch->sb_len = 0;
        ch->client_sock = client_sock;
        update_led_for_uarts();

        char ip_str[16];
        inet_ntoa_r(client_addr.sin_addr, ip_str, sizeof(ip_str));
        ESP_LOGI(TAG, "[串口%d] 客户端已连接: %s:%u", ch->id + 1, ip_str, ntohs(client_addr.sin_port));

        while (ch->client_sock == client_sock) {
            int len = recv(client_sock, in_buf, TCP_CHUNK_SIZE, 0);
            if (len > 0) {
                process_tcp_to_uart(ch, client_sock, in_buf, len, out_buf);
            } else {
                break;
            }
        }

        if (ch->client_sock == client_sock) {
            close_client_socket(ch);
        }
    }
}

static esp_err_t init_single_channel(uart_ch_t *ch)
{
    uint32_t max_b = ch->is_rmt ? 115200 : 2500000;
    nvs_handle_t nvs;
    if (nvs_open("dap_cfg", NVS_READONLY, &nvs) == ESP_OK) {
        uint32_t saved_baud = 0;
        if (nvs_get_u32(nvs, ch->nvs_key, &saved_baud) == ESP_OK &&
            saved_baud >= 9600 && saved_baud <= max_b) {
            ch->baudrate = saved_baud;
        }
        nvs_close(nvs);
    }

#if CONFIG_IDF_TARGET_ESP32S3
    if (ch->is_rmt) {
        ESP_ERROR_CHECK(rmt_uart_init(ch->tx_pin, ch->rx_pin, ch->baudrate));
    } else
#endif
    {
        uart_config_t uart_cfg = {
            .baud_rate  = (int)ch->baudrate,
            .data_bits  = UART_DATA_8_BITS,
            .parity     = UART_PARITY_DISABLE,
            .stop_bits  = UART_STOP_BITS_1,
            .flow_ctrl  = UART_HW_FLOWCTRL_DISABLE,
            .source_clk = UART_SCLK_DEFAULT,
        };
        ESP_ERROR_CHECK(uart_driver_install(ch->uart_num, ch->rx_buf_size, ch->tx_buf_size, 0, NULL, 0));
        ESP_ERROR_CHECK(uart_param_config(ch->uart_num, &uart_cfg));
        ESP_ERROR_CHECK(uart_set_pin(ch->uart_num, ch->tx_pin, ch->rx_pin, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE));
        ESP_ERROR_CHECK(gpio_set_pull_mode(ch->rx_pin, GPIO_PULLUP_ONLY));
    }

    char rx_name[24], tx_name[24];
    snprintf(rx_name, sizeof(rx_name), "uart%d_rx", ch->id + 1);
    snprintf(tx_name, sizeof(tx_name), "uart%d_tx", ch->id + 1);
    xTaskCreate(uart_rx_to_tcp_task, rx_name, 3072, ch, 6, NULL);
    xTaskCreate(tcp_server_to_uart_task, tx_name, 3072, ch, 6, NULL);
    return ESP_OK;
}

esp_err_t uart_bridge_init(uint16_t port1, uint16_t port2)
{
    const board_pin_cfg_t *pins = pin_config_get();
    s_ch[0].tcp_port = port1;
    s_ch[0].tx_pin = pins->uart1_tx;
    s_ch[0].rx_pin = pins->uart1_rx;

    s_ch[1].tcp_port = port2;
    s_ch[1].tx_pin = pins->uart2_tx;
    s_ch[1].rx_pin = pins->uart2_rx;

#if CONFIG_IDF_TARGET_ESP32S3
    s_ch[2].tcp_port = port2 + 1; // 8082
    s_ch[2].tx_pin = pins->uart3_tx;
    s_ch[2].rx_pin = pins->uart3_rx;

    s_ch[3].tcp_port = port2 + 2; // 8083
    s_ch[3].tx_pin = pins->uart4_tx;
    s_ch[3].rx_pin = pins->uart4_rx;
#endif

    for (int i = 0; i < UART_BRIDGE_CH_COUNT; i++) {
        ESP_ERROR_CHECK(init_single_channel(&s_ch[i]));
    }
    return ESP_OK;
}

void uart_bridge_usb_tx_from_pc(int ch_idx, const uint8_t *data, size_t len)
{
    if (ch_idx < 0 || ch_idx >= UART_BRIDGE_CH_COUNT || !data || len == 0) return;
    uart_ch_t *ch = &s_ch[ch_idx];
#if CONFIG_IDF_TARGET_ESP32S3
    if (ch->is_rmt) rmt_uart_write_bytes(data, len);
    else            uart_write_bytes(ch->uart_num, data, len);
#else
    uart_write_bytes(ch->uart_num, data, len);
#endif
}

void uart_bridge_set_usb_rx_cb(uart_usb_rx_cb_t cb)
{
    s_usb_rx_cb = cb;
}

esp_err_t uart_bridge_set_baudrate_ch(int ch_idx, uint32_t baudrate)
{
    if (ch_idx < 0 || ch_idx >= UART_BRIDGE_CH_COUNT) {
        return ESP_ERR_INVALID_ARG;
    }
    uart_ch_t *ch = &s_ch[ch_idx];
    uint32_t max_b = ch->is_rmt ? 115200 : 2500000;
    if (baudrate < 9600 || baudrate > max_b) {
        return ESP_ERR_INVALID_ARG;
    }
    esp_err_t err;
#if CONFIG_IDF_TARGET_ESP32S3
    if (ch->is_rmt) err = rmt_uart_set_baudrate(baudrate);
    else            err = uart_set_baudrate(ch->uart_num, baudrate);
#else
    err = uart_set_baudrate(ch->uart_num, baudrate);
#endif
    if (err == ESP_OK) {
        ch->baudrate = baudrate;
        nvs_handle_t nvs;
        if (nvs_open("dap_cfg", NVS_READWRITE, &nvs) == ESP_OK) {
            nvs_set_u32(nvs, ch->nvs_key, baudrate);
            nvs_commit(nvs);
            nvs_close(nvs);
        }
        ESP_LOGI(TAG, "[串口%d] 波特率已实时切换并保存: %lu bps", ch->id + 1, (unsigned long)baudrate);
    }
    return err;
}

uint32_t uart_bridge_get_baudrate_ch(int ch_idx)
{
    if (ch_idx < 0 || ch_idx >= UART_BRIDGE_CH_COUNT) {
        return 0;
    }
    return s_ch[ch_idx].baudrate;
}
