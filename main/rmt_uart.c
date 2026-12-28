#include "sdkconfig.h"
#if CONFIG_IDF_TARGET_ESP32S3

#include "rmt_uart.h"
#include <string.h>
#include <stdlib.h>
#include "esp_log.h"
#include "driver/rmt_tx.h"
#include "driver/rmt_rx.h"
#include "freertos/queue.h"
#include "freertos/semphr.h"
#include "freertos/ringbuf.h"

static const char *TAG = "rmt_uart";

#define RMT_UART_RES_HZ     1000000U  // 1 MHz -> 1 us / tick
#define RMT_UART_RX_SYMS    128

static rmt_channel_handle_t s_tx_ch = NULL;
static rmt_encoder_handle_t s_tx_enc = NULL;
static rmt_channel_handle_t s_rx_ch = NULL;
static SemaphoreHandle_t    s_tx_mtx = NULL;
static QueueHandle_t        s_rx_evt_q = NULL;
static RingbufHandle_t      s_rx_rb = NULL;
static volatile uint32_t    s_bit_us = 9; // ~115200 bps
static volatile uint32_t    s_baud = 115200;

static bool IRAM_ATTR rmt_rx_done_cb(rmt_channel_handle_t ch, const rmt_rx_done_event_data_t *edata, void *user_data)
{
    BaseType_t hp = pdFALSE;
    xQueueSendFromISR(s_rx_evt_q, edata, &hp);
    return hp == pdTRUE;
}

static void rmt_uart_decode_symbols(const rmt_symbol_word_t *syms, size_t num)
{
    uint32_t bit_us = s_bit_us;
    if (bit_us == 0) bit_us = 9;
    uint32_t half_bit = bit_us / 2;

    // Expand RMT level/duration runs into sampled 8N1 bytes
    bool in_byte = false;
    int bit_idx = 0; // -1 = start bit, 0..7 = data bits
    uint8_t cur_byte = 0;
    uint32_t accum = 0;
    uint8_t out_buf[64];
    int out_n = 0;

    for (size_t i = 0; i < num; i++) {
        uint16_t durs[2] = { syms[i].duration0, syms[i].duration1 };
        uint16_t lvls[2] = { syms[i].level0,    syms[i].level1 };
        for (int k = 0; k < 2; k++) {
            uint32_t d = durs[k];
            uint32_t l = lvls[k];
            if (d == 0) {
                // End-of-frame idle (line stayed HIGH -> finish remaining 1 bits)
                if (in_byte) {
                    while (bit_idx < 8) {
                        if (bit_idx >= 0) cur_byte |= (uint8_t)(1U << bit_idx);
                        bit_idx++;
                    }
                    if (out_n < (int)sizeof(out_buf)) out_buf[out_n++] = cur_byte;
                    in_byte = false;
                }
                continue;
            }

            uint32_t rem = d;
            while (rem > 0) {
                if (!in_byte) {
                    if (l == 0) {
                        in_byte = true;
                        bit_idx = -1;
                        cur_byte = 0;
                        accum = 0;
                    } else {
                        break;
                    }
                }
                uint32_t need = (bit_idx == -1) ? (bit_us + half_bit) : bit_us;
                if (accum + rem < need) {
                    accum += rem;
                    rem = 0;
                } else {
                    uint32_t take = need - accum;
                    rem -= take;
                    accum = 0;
                    if (bit_idx == -1) {
                        bit_idx = 0;
                    } else if (bit_idx < 8) {
                        if (l) cur_byte |= (uint8_t)(1U << bit_idx);
                        bit_idx++;
                        if (bit_idx == 8) {
                            if (out_n < (int)sizeof(out_buf)) out_buf[out_n++] = cur_byte;
                            in_byte = false;
                            // Skip stop bit (~half bit remaining)
                            if (rem > half_bit) rem -= half_bit; else rem = 0;
                        }
                    }
                }
            }
        }
    }
    if (out_n > 0 && s_rx_rb) {
        xRingbufferSend(s_rx_rb, out_buf, out_n, 0);
    }
}

static void rmt_uart_rx_task(void *arg)
{
    rmt_symbol_word_t *rx_buf = malloc(RMT_UART_RX_SYMS * sizeof(rmt_symbol_word_t));
    if (!rx_buf) {
        vTaskDelete(NULL);
        return;
    }
    rmt_rx_done_event_data_t evt;
    while (1) {
        uint32_t max_idle_us = s_bit_us * 12;
        if (max_idle_us < 120) max_idle_us = 120;
        if (max_idle_us > 15000) max_idle_us = 15000;
        rmt_receive_config_t rx_cfg = {
            .signal_range_min_ns = 1000,
            .signal_range_max_ns = max_idle_us * 1000U,
        };
        if (rmt_receive(s_rx_ch, rx_buf, RMT_UART_RX_SYMS * sizeof(rmt_symbol_word_t), &rx_cfg) == ESP_OK) {
            if (xQueueReceive(s_rx_evt_q, &evt, pdMS_TO_TICKS(200)) == pdTRUE) {
                rmt_uart_decode_symbols(evt.received_symbols, evt.num_symbols);
            }
        } else {
            vTaskDelay(pdMS_TO_TICKS(10));
        }
    }
}

esp_err_t rmt_uart_set_baudrate(uint32_t baudrate)
{
    if (baudrate < 9600 || baudrate > 115200) {
        return ESP_ERR_INVALID_ARG;
    }
    s_baud = baudrate;
    s_bit_us = (RMT_UART_RES_HZ + baudrate / 2) / baudrate;
    return ESP_OK;
}

int rmt_uart_write_bytes(const uint8_t *data, size_t len)
{
    if (!s_tx_ch || !s_tx_enc || !data || len == 0) return 0;
    if (xSemaphoreTake(s_tx_mtx, pdMS_TO_TICKS(500)) != pdTRUE) return 0;

    uint16_t b = (uint16_t)s_bit_us;
    rmt_symbol_word_t syms[5]; // 10 bits = 5 symbols per byte
    rmt_transmit_config_t tx_cfg = { .loop_count = 0, .flags.eot_level = 1 };

    for (size_t i = 0; i < len; i++) {
        uint8_t byte = data[i];
        // bit0 = start(0), bit1..8 = data LSB..MSB, bit9 = stop(1)
        uint32_t bits10 = ((uint32_t)byte << 1) | (1U << 9);
        for (int s = 0; s < 5; s++) {
            syms[s].level0 = (bits10 >> (s * 2)) & 1U;
            syms[s].duration0 = b;
            syms[s].level1 = (bits10 >> (s * 2 + 1)) & 1U;
            syms[s].duration1 = b;
        }
        if (rmt_transmit(s_tx_ch, s_tx_enc, syms, sizeof(syms), &tx_cfg) == ESP_OK) {
            rmt_tx_wait_all_done(s_tx_ch, pdMS_TO_TICKS(20));
        }
    }
    xSemaphoreGive(s_tx_mtx);
    return (int)len;
}

int rmt_uart_read_bytes(uint8_t *buf, size_t max_len, TickType_t timeout_ticks)
{
    if (!s_rx_rb || !buf || max_len == 0) {
        vTaskDelay(timeout_ticks);
        return 0;
    }
    size_t got = 0;
    void *item = xRingbufferReceiveUpTo(s_rx_rb, &got, timeout_ticks, max_len);
    if (!item || got == 0) return 0;
    memcpy(buf, item, got);
    vRingbufferReturnItem(s_rx_rb, item);
    return (int)got;
}

esp_err_t rmt_uart_init(gpio_num_t tx_pin, gpio_num_t rx_pin, uint32_t baudrate)
{
    if (baudrate > 115200) baudrate = 115200;
    rmt_uart_set_baudrate(baudrate);

    s_tx_mtx = xSemaphoreCreateMutex();
    s_rx_evt_q = xQueueCreate(4, sizeof(rmt_rx_done_event_data_t));
    s_rx_rb = xRingbufferCreate(4096, RINGBUF_TYPE_BYTEBUF);

    // TX channel
    rmt_tx_channel_config_t tx_cfg = {
        .gpio_num = tx_pin,
        .clk_src = RMT_CLK_SRC_DEFAULT,
        .resolution_hz = RMT_UART_RES_HZ,
        .mem_block_symbols = 64,
        .trans_queue_depth = 2,
    };
    ESP_ERROR_CHECK(rmt_new_tx_channel(&tx_cfg, &s_tx_ch));
    rmt_copy_encoder_config_t copy_cfg = {};
    ESP_ERROR_CHECK(rmt_new_copy_encoder(&copy_cfg, &s_tx_enc));
    ESP_ERROR_CHECK(rmt_enable(s_tx_ch));

    // Set idle HIGH on TX
    rmt_symbol_word_t idle_sym = { .level0 = 1, .duration0 = 10, .level1 = 1, .duration1 = 10 };
    rmt_transmit_config_t tcfg = { .loop_count = 0, .flags.eot_level = 1 };
    rmt_transmit(s_tx_ch, s_tx_enc, &idle_sym, sizeof(idle_sym), &tcfg);
    rmt_tx_wait_all_done(s_tx_ch, pdMS_TO_TICKS(10));

    // RX channel
    gpio_set_pull_mode(rx_pin, GPIO_PULLUP_ONLY);
    rmt_rx_channel_config_t rx_cfg = {
        .gpio_num = rx_pin,
        .clk_src = RMT_CLK_SRC_DEFAULT,
        .resolution_hz = RMT_UART_RES_HZ,
        .mem_block_symbols = 128,
    };
    ESP_ERROR_CHECK(rmt_new_rx_channel(&rx_cfg, &s_rx_ch));
    rmt_rx_event_callbacks_t cbs = { .on_recv_done = rmt_rx_done_cb };
    ESP_ERROR_CHECK(rmt_rx_register_event_callbacks(s_rx_ch, &cbs, NULL));
    ESP_ERROR_CHECK(rmt_enable(s_rx_ch));

    xTaskCreate(rmt_uart_rx_task, "rmt_u4_rx", 3072, NULL, 5, NULL);
    ESP_LOGI(TAG, "RMT 硬件串口4已就绪! TX=%d RX=%d @ %lu bps", tx_pin, rx_pin, (unsigned long)s_baud);
    return ESP_OK;
}
#endif
