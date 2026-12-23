#include "led_status.h"
#include "board_pins.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static volatile led_state_t s_current_state = LED_STATE_OFF;

static void led_set_raw(bool on)
{
    int level = on ? STATUS_LED_ACTIVE_LEVEL : !STATUS_LED_ACTIVE_LEVEL;
    gpio_set_level(PIN_STATUS_LED, level);
}

static void led_task(void *arg)
{
    bool toggle = false;
    while (1) {
        switch (s_current_state) {
        case LED_STATE_OFF:
            led_set_raw(false);
            vTaskDelay(pdMS_TO_TICKS(200));
            break;
        case LED_STATE_CONNECTING:
            toggle = !toggle;
            led_set_raw(toggle);
            vTaskDelay(pdMS_TO_TICKS(300));
            break;
        case LED_STATE_CONNECTED:
            led_set_raw(true);
            vTaskDelay(pdMS_TO_TICKS(200));
            break;
        case LED_STATE_ACTIVE:
            toggle = !toggle;
            led_set_raw(toggle);
            vTaskDelay(pdMS_TO_TICKS(60));
            break;
        }
    }
}

void led_status_init(void)
{
    gpio_config_t io_conf = {
        .pin_bit_mask = (1ULL << PIN_STATUS_LED),
        .mode = GPIO_MODE_OUTPUT,
        .pull_up_en = GPIO_PULLUP_DISABLE,
        .pull_down_en = GPIO_PULLDOWN_DISABLE,
        .intr_type = GPIO_INTR_DISABLE,
    };
    gpio_config(&io_conf);
    led_set_raw(false);

    // 最低优先级任务，绝不抢占 SWD 和串口资源
    xTaskCreate(led_task, "led_task", 2048, NULL, 1, NULL);
}

void led_status_set(led_state_t state)
{
    s_current_state = state;
}
