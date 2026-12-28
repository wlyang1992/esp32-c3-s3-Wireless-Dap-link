#include "wifi_manager.h"
#include "wifi_config.h"
#include "board_pins.h"
#include "led_status.h"
#include "offline_flash.h"

#include <string.h>
#include <stdlib.h>
#include <stdio.h>
#include "esp_log.h"
#include "esp_wifi.h"
#include "esp_mac.h"
#include "esp_event.h"
#include "esp_netif.h"
#include "driver/gpio.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "lwip/sockets.h"
#include "nvs.h"

static const char *TAG = "wifi_mgr";

#define WIFI_MAX_RETRY_BEFORE_AP    5
#define PIN_BOOT_BUTTON             PIN_BOOT_BUTTON_GPIO
#define DISCOVERY_UDP_PORT          3241

static volatile bool s_connected = false;
static volatile bool s_ap_active = false;
static volatile bool s_scanning = false;
static int s_retry_count = 0;
static char s_cur_ssid[33] = {0};
static char s_cur_pass[65] = {0};
static char s_cur_ip[16] = {0};

static void start_fallback_ap(void)
{
    if (s_ap_active) {
        return;
    }
    s_ap_active = true;

    wifi_config_t ap_cfg = {0};
    strncpy((char *)ap_cfg.ap.ssid, WIFI_AP_SSID, sizeof(ap_cfg.ap.ssid) - 1);
    ap_cfg.ap.ssid_len = strlen(WIFI_AP_SSID);
    strncpy((char *)ap_cfg.ap.password, WIFI_AP_PASSWORD, sizeof(ap_cfg.ap.password) - 1);
    ap_cfg.ap.max_connection = 2;
    ap_cfg.ap.authmode = WIFI_AUTH_WPA2_PSK;
    ap_cfg.ap.channel = 1;

    ESP_LOGW(TAG, "================================================");
    ESP_LOGW(TAG, "配网热点已开启!");
    ESP_LOGW(TAG, "热点名称: %s | 密码: %s", WIFI_AP_SSID, WIFI_AP_PASSWORD);
    ESP_LOGW(TAG, "连上热点后浏览器打开: http://192.168.4.1/wifi 扫描配网");
    ESP_LOGW(TAG, "================================================");

    esp_wifi_set_mode(WIFI_MODE_APSTA);
    esp_wifi_set_config(WIFI_IF_AP, &ap_cfg);
    esp_wifi_set_max_tx_power(34);
}

void wifi_manager_force_ap(void)
{
    start_fallback_ap();
}

// 监听板载 BOOT 按键 (GPIO9)：短按启动脱机烧录，长按 3 秒强制开启配网热点
static void boot_button_task(void *arg)
{
    gpio_config_t btn_cfg = {
        .pin_bit_mask = (1ULL << PIN_BOOT_BUTTON),
        .mode = GPIO_MODE_INPUT,
        .pull_up_en = GPIO_PULLUP_ENABLE,
        .pull_down_en = GPIO_PULLDOWN_DISABLE,
        .intr_type = GPIO_INTR_DISABLE,
    };
    gpio_config(&btn_cfg);

    int hold_ms = 0;
    while (1) {
        if (gpio_get_level(PIN_BOOT_BUTTON) == 0) {
            hold_ms += 20;
            if (hold_ms >= 3000) {
                ESP_LOGW(TAG, "检测到长按 BOOT 键 3 秒，手动启动配网热点!");
                wifi_manager_force_ap();
                led_status_set_offline(LED_STATE_CONNECTING, false);
                while (gpio_get_level(PIN_BOOT_BUTTON) == 0) {
                    vTaskDelay(pdMS_TO_TICKS(50));
                }
                hold_ms = 0;
            }
        } else {
            if (hold_ms >= 40 && hold_ms < 2500) {
                ESP_LOGI(TAG, "检测到短按 BOOT 键 (%d ms)，触发脱机一键烧录!", hold_ms);
                offline_flash_start_async();
            }
            hold_ms = 0;
        }
        vTaskDelay(pdMS_TO_TICKS(20));
    }
}

static void wifi_event_handler(void *arg, esp_event_base_t event_base,
                               int32_t event_id, void *event_data)
{
    if (event_base == WIFI_EVENT && event_id == WIFI_EVENT_STA_START) {
        if (s_cur_ssid[0] != '\0') {
            ESP_LOGI(TAG, "Wi-Fi 启动，正在连接热点: %s", s_cur_ssid);
            led_status_set(LED_STATE_CONNECTING);
            esp_wifi_connect();
        } else {
            start_fallback_ap();
        }
    } else if (event_base == WIFI_EVENT && event_id == WIFI_EVENT_STA_DISCONNECTED) {
        wifi_event_sta_disconnected_t *disc = (wifi_event_sta_disconnected_t *)event_data;
        s_connected = false;
        // 正在执行网页 Wi-Fi 扫描时暂停自动重连，防止与 esp_wifi_scan_start 冲突
        if (s_scanning) {
            return;
        }
        s_retry_count++;
        led_status_set(LED_STATE_CONNECTING);
        ESP_LOGW(TAG, "Wi-Fi 断开 (reason=%d, 第 %d 次)，尝试重连...", disc->reason, s_retry_count);

        if (s_retry_count >= WIFI_MAX_RETRY_BEFORE_AP && !s_ap_active) {
            start_fallback_ap();
        }
        esp_wifi_connect();
    } else if (event_base == IP_EVENT && event_id == IP_EVENT_STA_GOT_IP) {
        ip_event_got_ip_t *event = (ip_event_got_ip_t *)event_data;
        s_connected = true;
        s_retry_count = 0;
        led_status_set(LED_STATE_CONNECTED);

        if (s_ap_active) {
            s_ap_active = false;
            esp_wifi_set_mode(WIFI_MODE_STA);
            ESP_LOGI(TAG, "已成功连上路由器，自动关闭临时配网热点");
        }

        wifi_ap_record_t ap_info;
        int8_t rssi = 0;
        if (esp_wifi_sta_get_ap_info(&ap_info) == ESP_OK) {
            rssi = ap_info.rssi;
        }
        snprintf(s_cur_ip, sizeof(s_cur_ip), IPSTR, IP2STR(&event->ip_info.ip));
        ESP_LOGI(TAG, "========================================");
        ESP_LOGI(TAG, "Wi-Fi 连接成功! IP: %s | 信号 RSSI: %d dBm", s_cur_ip, rssi);
        ESP_LOGI(TAG, "========================================");
    }
}

static void load_credentials_from_nvs(void)
{
    strncpy(s_cur_ssid, WIFI_SSID, sizeof(s_cur_ssid) - 1);
    strncpy(s_cur_pass, WIFI_PASSWORD, sizeof(s_cur_pass) - 1);

    nvs_handle_t nvs;
    if (nvs_open("dap_cfg", NVS_READONLY, &nvs) == ESP_OK) {
        size_t ssid_len = sizeof(s_cur_ssid);
        size_t pass_len = sizeof(s_cur_pass);
        char saved_ssid[33] = {0};
        char saved_pass[65] = {0};
        if (nvs_get_str(nvs, "wifi_ssid", saved_ssid, &ssid_len) == ESP_OK && saved_ssid[0] != '\0') {
            strncpy(s_cur_ssid, saved_ssid, sizeof(s_cur_ssid) - 1);
            if (nvs_get_str(nvs, "wifi_pass", saved_pass, &pass_len) == ESP_OK) {
                strncpy(s_cur_pass, saved_pass, sizeof(s_cur_pass) - 1);
            } else {
                s_cur_pass[0] = '\0';
            }
            ESP_LOGI(TAG, "已从 NVS 读取保存的 Wi-Fi: %s", s_cur_ssid);
        }
        nvs_close(nvs);
    }
}

esp_err_t wifi_manager_save_credentials(const char *ssid, const char *password)
{
    if (!ssid || ssid[0] == '\0') {
        return ESP_ERR_INVALID_ARG;
    }
    nvs_handle_t nvs;
    esp_err_t err = nvs_open("dap_cfg", NVS_READWRITE, &nvs);
    if (err != ESP_OK) {
        return err;
    }
    err = nvs_set_str(nvs, "wifi_ssid", ssid);
    if (err == ESP_OK) {
        err = nvs_set_str(nvs, "wifi_pass", password ? password : "");
    }
    if (err == ESP_OK) {
        err = nvs_commit(nvs);
    }
    nvs_close(nvs);

    if (err == ESP_OK) {
        ESP_LOGI(TAG, "新 Wi-Fi 凭证已保存到 NVS: %s", ssid);
    }
    return err;
}

static int cmp_scan_item(const void *a, const void *b)
{
    const wifi_scan_item_t *ia = (const wifi_scan_item_t *)a;
    const wifi_scan_item_t *ib = (const wifi_scan_item_t *)b;
    return (int)ib->rssi - (int)ia->rssi; // 信号强的排前面
}

int wifi_manager_scan(wifi_scan_item_t *out_list, int max_items)
{
    if (!out_list || max_items <= 0) {
        return -1;
    }

    // 如果当前未连接且正在后台重连，先暂停重连避免 esp_wifi_scan_start 报状态冲突
    bool was_disconnected = !s_connected;
    s_scanning = true;
    if (was_disconnected) {
        esp_wifi_disconnect();
        vTaskDelay(pdMS_TO_TICKS(100));
    }

    wifi_scan_config_t scan_cfg = {
        .ssid = NULL,
        .bssid = NULL,
        .channel = 0,
        .show_hidden = false,
        .scan_type = WIFI_SCAN_TYPE_ACTIVE,
        .scan_time.active.min = 60,
        .scan_time.active.max = 120,
    };

    esp_err_t err = esp_wifi_scan_start(&scan_cfg, true);
    if (err != ESP_OK) {
        ESP_LOGW(TAG, "Wi-Fi 扫描失败: %s", esp_err_to_name(err));
        s_scanning = false;
        if (was_disconnected && s_cur_ssid[0] != '\0') {
            esp_wifi_connect();
        }
        return -1;
    }

    uint16_t ap_count = 0;
    esp_wifi_scan_get_ap_num(&ap_count);
    if (ap_count == 0) {
        s_scanning = false;
        if (was_disconnected && s_cur_ssid[0] != '\0') {
            esp_wifi_connect();
        }
        return 0;
    }

    if (ap_count > 32) {
        ap_count = 32;
    }
    wifi_ap_record_t *records = malloc(sizeof(wifi_ap_record_t) * ap_count);
    if (!records) {
        s_scanning = false;
        return -1;
    }
    esp_wifi_scan_get_ap_records(&ap_count, records);

    // 去重（同名热点保留信号最强的一个）
    int out_cnt = 0;
    for (int i = 0; i < ap_count; i++) {
        const char *name = (const char *)records[i].ssid;
        if (name[0] == '\0') continue;

        int dup = -1;
        for (int j = 0; j < out_cnt; j++) {
            if (strcmp(out_list[j].ssid, name) == 0) {
                dup = j;
                break;
            }
        }
        if (dup >= 0) {
            if (records[i].rssi > out_list[dup].rssi) {
                out_list[dup].rssi = records[i].rssi;
                out_list[dup].encrypted = (records[i].authmode != WIFI_AUTH_OPEN);
            }
        } else if (out_cnt < max_items) {
            strncpy(out_list[out_cnt].ssid, name, sizeof(out_list[out_cnt].ssid) - 1);
            out_list[out_cnt].ssid[sizeof(out_list[out_cnt].ssid) - 1] = '\0';
            out_list[out_cnt].rssi = records[i].rssi;
            out_list[out_cnt].encrypted = (records[i].authmode != WIFI_AUTH_OPEN);
            out_cnt++;
        }
    }
    free(records);

    if (out_cnt > 1) {
        qsort(out_list, (size_t)out_cnt, sizeof(wifi_scan_item_t), cmp_scan_item);
    }

    s_scanning = false;
    if (was_disconnected && s_cur_ssid[0] != '\0' && !s_ap_active) {
        esp_wifi_connect();
    }

    ESP_LOGI(TAG, "Wi-Fi 扫描完成，共发现 %d 个 2.4GHz 热点", out_cnt);
    return out_cnt;
}

// 局域网 UDP 设备发现服务（监听 3241，响应 PC 托盘软件的 "C3DAP_DISCOVER" 广播）
static void udp_discovery_task(void *arg)
{
    uint8_t mac[6] = {0};
    esp_read_mac(mac, ESP_MAC_WIFI_STA);

    int sock = socket(AF_INET, SOCK_DGRAM, IPPROTO_IP);
    if (sock < 0) {
        vTaskDelete(NULL);
        return;
    }

    int opt = 1;
    setsockopt(sock, SOL_SOCKET, SO_REUSEADDR, &opt, sizeof(opt));

    struct sockaddr_in addr = {
        .sin_family = AF_INET,
        .sin_port = htons(DISCOVERY_UDP_PORT),
        .sin_addr.s_addr = htonl(INADDR_ANY),
    };
    if (bind(sock, (struct sockaddr *)&addr, sizeof(addr)) != 0) {
        close(sock);
        vTaskDelete(NULL);
        return;
    }

    char rx[64];
    char tx[160];
    while (1) {
        struct sockaddr_in from;
        socklen_t from_len = sizeof(from);
        int n = recvfrom(sock, rx, sizeof(rx) - 1, 0, (struct sockaddr *)&from, &from_len);
        if (n <= 0) {
            vTaskDelay(pdMS_TO_TICKS(50));
            continue;
        }
        rx[n] = '\0';
        if (strncmp(rx, "C3DAP_DISCOVER", 14) == 0 && s_connected && s_cur_ip[0] != '\0') {
            int len = snprintf(tx, sizeof(tx), "C3DAP_HERE|%s|%02X%02X%02X|%s|%s|%d",
                               s_cur_ip, mac[3], mac[4], mac[5], s_cur_ssid,
                               BOARD_CHIP_NAME, BOARD_UART_COUNT);
            sendto(sock, tx, len, 0, (struct sockaddr *)&from, from_len);
        }
    }
}

esp_err_t wifi_manager_init(void)
{
    load_credentials_from_nvs();

    ESP_ERROR_CHECK(esp_netif_init());
    ESP_ERROR_CHECK(esp_event_loop_create_default());
    esp_netif_create_default_wifi_sta();
    esp_netif_create_default_wifi_ap();

    wifi_init_config_t cfg = WIFI_INIT_CONFIG_DEFAULT();
    ESP_ERROR_CHECK(esp_wifi_init(&cfg));

    ESP_ERROR_CHECK(esp_event_handler_instance_register(
        WIFI_EVENT, ESP_EVENT_ANY_ID, &wifi_event_handler, NULL, NULL));
    ESP_ERROR_CHECK(esp_event_handler_instance_register(
        IP_EVENT, IP_EVENT_STA_GOT_IP, &wifi_event_handler, NULL, NULL));

    wifi_config_t wifi_config = {0};
    strncpy((char *)wifi_config.sta.ssid, s_cur_ssid, sizeof(wifi_config.sta.ssid) - 1);
    strncpy((char *)wifi_config.sta.password, s_cur_pass, sizeof(wifi_config.sta.password) - 1);
    wifi_config.sta.threshold.authmode = (s_cur_pass[0] != '\0') ? WIFI_AUTH_WPA2_PSK : WIFI_AUTH_OPEN;

    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
    ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA, &wifi_config));
    ESP_ERROR_CHECK(esp_wifi_start());

    // SuperMini 实测黄金功率：8.5dBm (34 * 0.25dBm)，高功率反而会自干扰导致重传延迟飙升
    ESP_ERROR_CHECK(esp_wifi_set_max_tx_power(34));

    // 关闭 Wi-Fi 省电模式，降低无线调试延迟
    ESP_ERROR_CHECK(esp_wifi_set_ps(WIFI_PS_NONE));

    // 启动板载 BOOT 按键监测任务（长按 3 秒强制开配网热点）
    xTaskCreate(boot_button_task, "boot_btn", 2048, NULL, 2, NULL);

    // 启动局域网 UDP 设备发现响应任务（端口 3241）
    xTaskCreate(udp_discovery_task, "udp_disc", 3072, NULL, 2, NULL);

    return ESP_OK;
}

bool wifi_manager_is_connected(void)
{
    return s_connected;
}

void wifi_manager_get_ssid(char *out_ssid, size_t max_len)
{
    if (out_ssid && max_len > 0) {
        strncpy(out_ssid, s_cur_ssid, max_len - 1);
        out_ssid[max_len - 1] = '\0';
    }
}

bool wifi_manager_is_ap_active(void)
{
    return s_ap_active;
}
