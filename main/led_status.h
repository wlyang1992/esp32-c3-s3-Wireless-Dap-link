#pragma once

typedef enum {
    LED_STATE_OFF = 0,          // 熄灭
    LED_STATE_CONNECTING,       // 慢闪：正在连接 Wi-Fi
    LED_STATE_CONNECTED,        // 常亮：Wi-Fi 已连接，待机就绪
    LED_STATE_ACTIVE,           // 快闪：正在进行 SWD 调试或串口高速传输
} led_state_t;

void led_status_init(void);
void led_status_set(led_state_t state);
