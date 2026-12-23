#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include "esp_err.h"

// 自动回退配网热点配置（连不上路由器或长按 BOOT 键 3 秒时开启）
#define WIFI_AP_SSID            "C3-DAPLink-Setup"
#define WIFI_AP_PASSWORD        "12345678"

typedef struct {
    char ssid[33];
    int8_t rssi;
    bool encrypted;
} wifi_scan_item_t;

/**
 * @brief 初始化 Wi-Fi（优先从 NVS 读取保存的 Wi-Fi，连不上自动开启配网热点）
 */
esp_err_t wifi_manager_init(void);

/**
 * @brief 查询当前 STA 是否已拿到 IP
 */
bool wifi_manager_is_connected(void);

/**
 * @brief 保存新的 Wi-Fi 账号密码到 NVS（掉电记忆）
 */
esp_err_t wifi_manager_save_credentials(const char *ssid, const char *password);

/**
 * @brief 获取当前配置的 Wi-Fi 名称
 */
void wifi_manager_get_ssid(char *out_ssid, size_t max_len);

/**
 * @brief 获取当前是否处于配网热点模式
 */
bool wifi_manager_is_ap_active(void);

/**
 * @brief 立即开启配网热点 (APSTA 模式，IP: 192.168.4.1)
 */
void wifi_manager_force_ap(void);

/**
 * @brief 扫描周边 2.4GHz Wi-Fi 热点（自动去重并按信号强度从强到弱排序）
 * @param out_list 输出数组
 * @param max_items 最多返回条数
 * @return 实际扫描到的去重热点数量，失败返回 -1
 */
int wifi_manager_scan(wifi_scan_item_t *out_list, int max_items);
