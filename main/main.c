#include "esp_log.h"
#include "nvs_flash.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

#include "board_pins.h"
#include "pin_config.h"
#include "wifi_config.h"
#include "led_status.h"
#include "wifi_manager.h"
#include "uart_bridge.h"
#include "swd_driver.h"
#include "elaphure_server.h"
#include "offline_flash.h"
#include "usb_dap.h"
#include "web_console.h"

static const char *TAG = "main";

void app_main(void)
{
    // 1. 初始化 NVS
    esp_err_t ret = nvs_flash_init();
    if (ret == ESP_ERR_NVS_NO_FREE_PAGES || ret == ESP_ERR_NVS_NEW_VERSION_FOUND) {
        ESP_ERROR_CHECK(nvs_flash_erase());
        ret = nvs_flash_init();
    }
    ESP_ERROR_CHECK(ret);

    // 1.5 加载 NVS 中的自定义管脚配置（必须在外设初始化前调用）
    pin_config_init();
    const board_pin_cfg_t *pins = pin_config_get();

    ESP_LOGI(TAG, "================================================");
    ESP_LOGI(TAG, "  %s Wireless DAPLink + %d路无线串口", BOARD_CHIP_NAME, BOARD_UART_COUNT);
    ESP_LOGI(TAG, "  SWD: nRST=%d SWCLK=%d SWDIO=%d | U1: TX=%d RX=%d | U2: TX=%d RX=%d",
             pins->swd_nrst, pins->swd_clk, pins->swd_dio,
             pins->uart1_tx, pins->uart1_rx,
             pins->uart2_tx, pins->uart2_rx);
#if CONFIG_IDF_TARGET_ESP32S3
    ESP_LOGI(TAG, "  U3: TX=%d RX=%d | U4(RMT): TX=%d RX=%d | USB: CMSIS-DAP v2 + CDC",
             pins->uart3_tx, pins->uart3_rx,
             pins->uart4_tx, pins->uart4_rx);
#endif
    ESP_LOGI(TAG, "================================================");

    // 2. 启动板载状态灯 (GPIO8)
    led_status_init();

    // 3. 初始化硬件 SPI2 SWD 驱动（默认 1MHz，Keil 连接后可动态调速至最高 20MHz）
    ESP_ERROR_CHECK(swd_init(1000000));

    // 3.5 初始化离线脱机烧录存储分区（2.75 MB）
    offline_flash_init();

    // 4. 启动低延迟 Wi-Fi 连接
    ESP_ERROR_CHECK(wifi_manager_init());

    // 5. 启动多路无线串口桥接（C3: 2路 8080/8081; S3: 4路 8080..8083）
    ESP_ERROR_CHECK(uart_bridge_init(UART_TCP_PORT, UART2_TCP_PORT));

    // 5.5 ESP32-S3 启动原生 USB 复合设备（CMSIS-DAP v2 WinUSB + CDC UART1）
    ESP_ERROR_CHECK(usb_dap_init());

    // 6. 启动 elaphureLink 无线 DAPLink 服务（端口 3240）
    ESP_ERROR_CHECK(elaphure_server_init(DAP_TCP_PORT));

    // 7. 启动内置网页控制台（端口 80：实时切换波特率 + 一键复位目标板）
    ESP_ERROR_CHECK(web_console_init());

    // 等待 2 秒让 USB 日志串口就绪，再做一次开机 SWD 读写自检
    vTaskDelay(pdMS_TO_TICKS(2000));
    uint32_t idcode = 0;
    if (swd_read_idcode(&idcode)) {
        ESP_LOGI(TAG, "开机自检发现目标芯片! IDCODE = 0x%08lX", (unsigned long)idcode);
    } else {
        ESP_LOGI(TAG, "开机自检暂未检测到目标芯片（可在随时接入后使用 Keil 连接）");
    }

    while (1) {
        vTaskDelay(pdMS_TO_TICKS(15000));
        if (wifi_manager_is_connected()) {
            ESP_LOGI(TAG, "运行正常 | SWD=%lu Hz | 串口1=%lu | 串口2=%lu | 空闲内存=%lu bytes",
                     (unsigned long)swd_get_clock(),
                     (unsigned long)uart_bridge_get_baudrate_ch(0),
                     (unsigned long)uart_bridge_get_baudrate_ch(1),
                     (unsigned long)esp_get_free_heap_size());
        }
    }
}
