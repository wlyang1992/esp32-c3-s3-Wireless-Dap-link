#pragma once

typedef enum {
    LED_STATE_OFF = 0,          // 熄灭（离线烧录失败长灭）
    LED_STATE_CONNECTING,       // 慢闪：正在连接 Wi-Fi
    LED_STATE_CONNECTED,        // 常亮：Wi-Fi 已连接，或离线烧录成功常亮
    LED_STATE_ACTIVE,           // 极快闪：正在进行 SWD 调试或串口高速传输
    LED_STATE_OFFLINE_FLASH,    // 250ms 规律闪烁：正在执行脱机烧录
} led_state_t;

void led_status_init(void);
void led_status_set(led_state_t state);
void led_status_set_offline(led_state_t state, bool hold_override);
