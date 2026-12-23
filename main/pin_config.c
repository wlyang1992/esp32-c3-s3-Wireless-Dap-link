#include "pin_config.h"
#include "board_pins.h"
#include "esp_log.h"
#include "nvs.h"

static const char *TAG = "pin_cfg";

static board_pin_cfg_t s_pins = {
    .swd_nrst = PIN_NRESET,
    .swd_clk  = PIN_SWCLK,
    .swd_dio  = PIN_SWDIO,
    .uart1_tx = PIN_TARGET_UART_TX,
    .uart1_rx = PIN_TARGET_UART_RX,
    .uart2_tx = PIN_TARGET_UART2_TX,
    .uart2_rx = PIN_TARGET_UART2_RX,
};

// ESP32-C3 SuperMini 允许自由分配的安全 GPIO（严格避开 8=LED, 9=BOOT, 11..17=Flash, 18..19=USB）
static bool is_allowed_gpio(int pin)
{
    static const int allowed[] = {0, 1, 2, 3, 4, 5, 6, 7, 10, 20, 21};
    for (size_t i = 0; i < sizeof(allowed) / sizeof(allowed[0]); i++) {
        if (pin == allowed[i]) {
            return true;
        }
    }
    return false;
}

bool pin_config_validate(const board_pin_cfg_t *cfg)
{
    if (!cfg) return false;
    int arr[7] = {
        (int)cfg->swd_nrst, (int)cfg->swd_clk, (int)cfg->swd_dio,
        (int)cfg->uart1_tx, (int)cfg->uart1_rx,
        (int)cfg->uart2_tx, (int)cfg->uart2_rx
    };
    for (int i = 0; i < 7; i++) {
        if (!is_allowed_gpio(arr[i])) {
            return false;
        }
        for (int j = i + 1; j < 7; j++) {
            if (arr[i] == arr[j]) {
                return false; // 管脚冲突
            }
        }
    }
    return true;
}

void pin_config_init(void)
{
    nvs_handle_t nvs;
    if (nvs_open("dap_cfg", NVS_READONLY, &nvs) != ESP_OK) {
        return;
    }

    board_pin_cfg_t loaded = s_pins;
    int32_t v = 0;
    bool has_saved = false;

    if (nvs_get_i32(nvs, "p_nrst", &v) == ESP_OK) { loaded.swd_nrst = (gpio_num_t)v; has_saved = true; }
    if (nvs_get_i32(nvs, "p_clk",  &v) == ESP_OK) { loaded.swd_clk  = (gpio_num_t)v; has_saved = true; }
    if (nvs_get_i32(nvs, "p_dio",  &v) == ESP_OK) { loaded.swd_dio  = (gpio_num_t)v; has_saved = true; }
    if (nvs_get_i32(nvs, "p_u1tx", &v) == ESP_OK) { loaded.uart1_tx = (gpio_num_t)v; has_saved = true; }
    if (nvs_get_i32(nvs, "p_u1rx", &v) == ESP_OK) { loaded.uart1_rx = (gpio_num_t)v; has_saved = true; }
    if (nvs_get_i32(nvs, "p_u2tx", &v) == ESP_OK) { loaded.uart2_tx = (gpio_num_t)v; has_saved = true; }
    if (nvs_get_i32(nvs, "p_u2rx", &v) == ESP_OK) { loaded.uart2_rx = (gpio_num_t)v; has_saved = true; }
    nvs_close(nvs);

    if (has_saved && pin_config_validate(&loaded)) {
        s_pins = loaded;
        ESP_LOGI(TAG, "已从 NVS 加载自定义管脚配置");
    }
}

const board_pin_cfg_t *pin_config_get(void)
{
    return &s_pins;
}

esp_err_t pin_config_save(const board_pin_cfg_t *cfg)
{
    if (!pin_config_validate(cfg)) {
        ESP_LOGW(TAG, "管脚配置非法或存在冲突，拒绝保存!");
        return ESP_ERR_INVALID_ARG;
    }

    nvs_handle_t nvs;
    esp_err_t err = nvs_open("dap_cfg", NVS_READWRITE, &nvs);
    if (err != ESP_OK) {
        return err;
    }

    nvs_set_i32(nvs, "p_nrst", (int32_t)cfg->swd_nrst);
    nvs_set_i32(nvs, "p_clk",  (int32_t)cfg->swd_clk);
    nvs_set_i32(nvs, "p_dio",  (int32_t)cfg->swd_dio);
    nvs_set_i32(nvs, "p_u1tx", (int32_t)cfg->uart1_tx);
    nvs_set_i32(nvs, "p_u1rx", (int32_t)cfg->uart1_rx);
    nvs_set_i32(nvs, "p_u2tx", (int32_t)cfg->uart2_tx);
    nvs_set_i32(nvs, "p_u2rx", (int32_t)cfg->uart2_rx);
    err = nvs_commit(nvs);
    nvs_close(nvs);

    if (err == ESP_OK) {
        s_pins = *cfg;
        ESP_LOGI(TAG, "新管脚已写入 NVS: nRST=%d CLK=%d DIO=%d | U1=%d/%d | U2=%d/%d",
                 cfg->swd_nrst, cfg->swd_clk, cfg->swd_dio,
                 cfg->uart1_tx, cfg->uart1_rx, cfg->uart2_tx, cfg->uart2_rx);
    }
    return err;
}
