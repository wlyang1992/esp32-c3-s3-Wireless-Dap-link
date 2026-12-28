#include "led_status.h"
#include "board_pins.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

#if STATUS_LED_IS_WS2812
#include "driver/rmt_tx.h"
#include <string.h>

static rmt_channel_handle_t s_led_chan = NULL;
static rmt_encoder_handle_t s_led_enc = NULL;

static void ws2812_set_rgb(uint8_t r, uint8_t g, uint8_t b)
{
    if (!s_led_chan || !s_led_enc) return;
    // ESP32-S3 SuperMini (747 V0.0.3) 板载 GPIO48 RGB 灯珠为 RGB 字节序（非 GRB）
    uint8_t rgb[3] = { r, g, b };
    rmt_transmit_config_t tx_cfg = { .loop_count = 0 };
    if (rmt_transmit(s_led_chan, s_led_enc, rgb, sizeof(rgb), &tx_cfg) == ESP_OK) {
        rmt_tx_wait_all_done(s_led_chan, pdMS_TO_TICKS(50));
    }
}

static void ws2812_init(void)
{
    rmt_tx_channel_config_t chan_cfg = {
        .gpio_num = PIN_STATUS_LED,
        .clk_src = RMT_CLK_SRC_DEFAULT,
        .resolution_hz = 10 * 1000 * 1000, // 10 MHz (100 ns/tick)
        .mem_block_symbols = 64,
        .trans_queue_depth = 2,
    };
    if (rmt_new_tx_channel(&chan_cfg, &s_led_chan) != ESP_OK) return;

    rmt_bytes_encoder_config_t enc_cfg = {
        .bit0 = { .level0 = 1, .duration0 = 3, .level1 = 0, .duration1 = 9 }, // 0.3us H, 0.9us L
        .bit1 = { .level0 = 1, .duration0 = 9, .level1 = 0, .duration1 = 3 }, // 0.9us H, 0.3us L
        .flags.msb_first = 1,
    };
    if (rmt_new_bytes_encoder(&enc_cfg, &s_led_enc) != ESP_OK) return;
    rmt_enable(s_led_chan);
    ws2812_set_rgb(0, 0, 0);
}
#endif

static volatile led_state_t s_current_state = LED_STATE_OFF;
static volatile bool s_offline_override = false;

static void led_set_color(uint8_t r, uint8_t g, uint8_t b)
{
#if STATUS_LED_IS_WS2812
    ws2812_set_rgb(r, g, b);
#else
    bool on = (r || g || b);
    int level = on ? STATUS_LED_ACTIVE_LEVEL : !STATUS_LED_ACTIVE_LEVEL;
    gpio_set_level(PIN_STATUS_LED, level);
#endif
}

static void led_task(void *arg)
{
    bool toggle = false;
    while (1) {
        switch (s_current_state) {
        case LED_STATE_OFF:
            led_set_color(0, 0, 0);
            vTaskDelay(pdMS_TO_TICKS(100));
            break;
        case LED_STATE_CONNECTING:
            toggle = !toggle;
            if (toggle) led_set_color(28, 16, 0); else led_set_color(0, 0, 0);
            vTaskDelay(pdMS_TO_TICKS(300));
            break;
        case LED_STATE_CONNECTED:
            if (s_offline_override) led_set_color(0, 32, 0);  // 离线烧录成功：绿色常亮
            else                    led_set_color(0, 14, 32); // Wi-Fi 就绪：蓝色常亮
            vTaskDelay(pdMS_TO_TICKS(100));
            break;
        case LED_STATE_ACTIVE:
            toggle = !toggle;
            if (toggle) led_set_color(18, 0, 32); else led_set_color(0, 0, 0);
            vTaskDelay(pdMS_TO_TICKS(60));
            break;
        case LED_STATE_OFFLINE_FLASH:
            toggle = !toggle;
            if (toggle) led_set_color(0, 28, 28); else led_set_color(0, 0, 0);
            vTaskDelay(pdMS_TO_TICKS(250));
            break;
        }
    }
}

void led_status_init(void)
{
#if STATUS_LED_IS_WS2812
    ws2812_init();
#else
    gpio_config_t io_conf = {
        .pin_bit_mask = (1ULL << PIN_STATUS_LED),
        .mode = GPIO_MODE_OUTPUT,
        .pull_up_en = GPIO_PULLUP_DISABLE,
        .pull_down_en = GPIO_PULLDOWN_DISABLE,
        .intr_type = GPIO_INTR_DISABLE,
    };
    gpio_config(&io_conf);
    led_set_color(0, 0, 0);
#endif
    xTaskCreate(led_task, "led_task", 2560, NULL, 1, NULL);
}

void led_status_set(led_state_t state)
{
    if (s_offline_override) {
        return;
    }
    s_current_state = state;
}

void led_status_set_offline(led_state_t state, bool hold_override)
{
    s_offline_override = hold_override;
    s_current_state = state;
}
