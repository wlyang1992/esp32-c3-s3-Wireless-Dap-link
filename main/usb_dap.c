#include "usb_dap.h"
#include "sdkconfig.h"

#if CONFIG_IDF_TARGET_ESP32S3

#include <string.h>
#include <stdio.h>
#include "esp_log.h"
#include "esp_mac.h"
#include "esp_system.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/semphr.h"
#include "tinyusb.h"
#include "tusb.h"

#include "cmsis_dap.h"
#include "uart_bridge.h"
#include "pin_config.h"
#include "offline_flash.h"
#include "wifi_manager.h"

static const char *TAG = "usb_dap";

// =========================================================================
// USB 复合设备描述符：CMSIS-DAP v2 (WinUSB Bulk) + USB CDC (UART1)
// =========================================================================
#define USB_VID             0x0D28      // ARM mbed / DAPLink 标准 VID
#define USB_PID             0x0204      // CMSIS-DAP 标准 PID (Keil/pyOCD/OpenOCD 免配置识别)
#define USB_BCD             0x0210      // USB 2.1 (BOS / MS OS 2.0 必需)

enum {
    ITF_NUM_VENDOR = 0,
    ITF_NUM_CDC    = 1,
    ITF_NUM_CDC_DATA = 2,
    ITF_NUM_TOTAL  = 3
};

#define EPNUM_VENDOR_OUT    0x01
#define EPNUM_VENDOR_IN     0x81
#define EPNUM_CDC_NOTIF     0x82
#define EPNUM_CDC_OUT       0x02
#define EPNUM_CDC_IN        0x83

#define TUSB_DESC_TOTAL_LEN (TUD_CONFIG_DESC_LEN + TUD_VENDOR_DESC_LEN + TUD_CDC_DESC_LEN)

static const tusb_desc_device_t s_desc_device = {
    .bLength            = sizeof(tusb_desc_device_t),
    .bDescriptorType    = TUSB_DESC_DEVICE,
    .bcdUSB             = USB_BCD,
    .bDeviceClass       = TUSB_CLASS_MISC,
    .bDeviceSubClass    = MISC_SUBCLASS_COMMON,
    .bDeviceProtocol    = MISC_PROTOCOL_IAD,
    .bMaxPacketSize0    = CFG_TUD_ENDPOINT0_SIZE,
    .idVendor           = USB_VID,
    .idProduct          = USB_PID,
    .bcdDevice          = 0x0200,
    .iManufacturer      = 0x01,
    .iProduct           = 0x02,
    .iSerialNumber      = 0x03,
    .bNumConfigurations = 0x01
};

static const uint8_t s_desc_configuration[] = {
    // Config: number, interface count, string index, total length, attribute, power in mA
    TUD_CONFIG_DESCRIPTOR(1, ITF_NUM_TOTAL, 0, TUSB_DESC_TOTAL_LEN, 0x00, 500),
    // Interface 0: CMSIS-DAP v2 Bulk Vendor (string idx 4 = "CMSIS-DAP v2")
    TUD_VENDOR_DESCRIPTOR(ITF_NUM_VENDOR, 4, EPNUM_VENDOR_OUT, EPNUM_VENDOR_IN, 64),
    // Interface 1-2: USB CDC 虚拟串口 (string idx 5 = "ESP32-S3 UART1")
    TUD_CDC_DESCRIPTOR(ITF_NUM_CDC, 5, EPNUM_CDC_NOTIF, 8, EPNUM_CDC_OUT, EPNUM_CDC_IN, 64),
};

static char s_serial_str[24] = "S3DAP000000";

static const char *s_string_desc[] = {
    (const char[]){ 0x09, 0x04 },       // 0: English (0x0409)
    "ESP32-S3 Wireless",                // 1: Manufacturer
    "ESP32-S3 CMSIS-DAP",               // 2: Product (必须包含 CMSIS-DAP)
    s_serial_str,                       // 3: Serial Number (由 MAC 生成)
    "CMSIS-DAP v2",                     // 4: Vendor Interface (pyOCD/Keil 识别关键字)
    "ESP32-S3 UART1 Bridge",            // 5: CDC Interface
};

// =========================================================================
// BOS + MS OS 2.0 WinUSB 描述符（Windows 10/11 自动加载 WinUSB，无需手动装驱动）
// =========================================================================
#define VENDOR_REQUEST_MS_OS_20     0x20
#define MS_OS_20_DESC_LEN           0xB2

#define BOS_TOTAL_LEN               (TUD_BOS_DESC_LEN + TUD_BOS_MICROSOFT_OS_DESC_LEN)

static const uint8_t s_desc_bos[] = {
    TUD_BOS_DESCRIPTOR(BOS_TOTAL_LEN, 1),
    TUD_BOS_MS_OS_20_DESCRIPTOR(MS_OS_20_DESC_LEN, VENDOR_REQUEST_MS_OS_20)
};

static const uint8_t s_desc_ms_os_20[] = {
    // Set header: length, type, windows version, total length
    U16_TO_U8S_LE(0x000A), U16_TO_U8S_LE(MS_OS_20_SET_HEADER_DESCRIPTOR),
    U32_TO_U8S_LE(0x06030000), U16_TO_U8S_LE(MS_OS_20_DESC_LEN),

    // Configuration subset header: length, type, configuration index, reserved, configuration total length
    U16_TO_U8S_LE(0x0008), U16_TO_U8S_LE(MS_OS_20_SUBSET_HEADER_CONFIGURATION),
    0, 0, U16_TO_U8S_LE(MS_OS_20_DESC_LEN - 0x0A),

    // Function Subset header: length, type, first interface, reserved, subset length
    U16_TO_U8S_LE(0x0008), U16_TO_U8S_LE(MS_OS_20_SUBSET_HEADER_FUNCTION),
    ITF_NUM_VENDOR, 0, U16_TO_U8S_LE(MS_OS_20_DESC_LEN - 0x0A - 0x08),

    // MS OS 2.0 Compatible ID descriptor: length, type, compatible ID, sub compatible ID
    U16_TO_U8S_LE(0x0014), U16_TO_U8S_LE(MS_OS_20_FEATURE_COMPATBLE_ID),
    'W', 'I', 'N', 'U', 'S', 'B', 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,

    // MS OS 2.0 Registry property descriptor: DeviceInterfaceGUIDs = {CDB3B5AD-293B-4663-AA36-1AAE46463776}
    U16_TO_U8S_LE(MS_OS_20_DESC_LEN - 0x0A - 0x08 - 0x08 - 0x14),
    U16_TO_U8S_LE(MS_OS_20_FEATURE_REG_PROPERTY),
    U16_TO_U8S_LE(0x0007),  // REG_MULTI_SZ
    U16_TO_U8S_LE(0x002A),  // PropertyNameLength (21 UTF-16LE chars)
    'D', 0, 'e', 0, 'v', 0, 'i', 0, 'c', 0, 'e', 0, 'I', 0, 'n', 0,
    't', 0, 'e', 0, 'r', 0, 'f', 0, 'a', 0, 'c', 0, 'e', 0, 'G', 0,
    'U', 0, 'I', 0, 'D', 0, 's', 0, 0, 0,
    U16_TO_U8S_LE(0x0050),  // PropertyDataLength (40 UTF-16LE chars)
    '{', 0, 'C', 0, 'D', 0, 'B', 0, '3', 0, 'B', 0, '5', 0, 'A', 0,
    'D', 0, '-', 0, '2', 0, '9', 0, '3', 0, 'B', 0, '-', 0, '4', 0,
    '6', 0, '6', 0, '3', 0, '-', 0, 'A', 0, 'A', 0, '3', 0, '6', 0,
    '-', 0, '1', 0, 'A', 0, 'A', 0, 'E', 0, '4', 0, '6', 0, '4', 0,
    '6', 0, '3', 0, '7', 0, '7', 0, '6', 0, '}', 0, 0, 0, 0, 0
};

TU_VERIFY_STATIC(sizeof(s_desc_ms_os_20) == MS_OS_20_DESC_LEN, "Incorrect MS OS 2.0 descriptor size");

uint8_t const *tud_descriptor_bos_cb(void)
{
    return s_desc_bos;
}

bool tud_vendor_control_xfer_cb(uint8_t rhport, uint8_t stage, tusb_control_request_t const *request)
{
    if (stage != CONTROL_STAGE_SETUP) {
        return true;
    }
    if (request->bmRequestType_bit.type == TUSB_REQ_TYPE_VENDOR &&
        request->bRequest == VENDOR_REQUEST_MS_OS_20 &&
        request->wIndex == 7) {
        return tud_control_xfer(rhport, request, (void *)(uintptr_t)s_desc_ms_os_20, MS_OS_20_DESC_LEN);
    }
    return false;
}

// =========================================================================
// 运行态回调与任务：CMSIS-DAP v2 + USB CDC <-> UART1
// =========================================================================
static SemaphoreHandle_t s_vendor_rx_sem = NULL;
static volatile bool s_usb_mounted = false;

static void usb_event_cb(tinyusb_event_t *event, void *arg)
{
    (void)arg;
    if (!event) return;
    if (event->id == TINYUSB_EVENT_ATTACHED) {
        s_usb_mounted = true;
    } else if (event->id == TINYUSB_EVENT_DETACHED) {
        s_usb_mounted = false;
    }
}

void tud_vendor_rx_cb(uint8_t itf, uint8_t const *buffer, uint16_t bufsize)
{
    (void)itf;
    (void)buffer;
    (void)bufsize;
    if (s_vendor_rx_sem) {
        xSemaphoreGive(s_vendor_rx_sem);
    }
}

void tud_cdc_rx_cb(uint8_t itf)
{
    if (itf != 0) return;
    uint8_t buf[512];
    while (tud_cdc_n_available(0) > 0) {
        uint32_t cnt = tud_cdc_n_read(0, buf, sizeof(buf));
        if (cnt > 0) {
            uart_bridge_usb_tx_from_pc(0, buf, cnt);
        } else {
            break;
        }
    }
}

void tud_cdc_line_coding_cb(uint8_t itf, cdc_line_coding_t const *p_line_coding)
{
    if (itf == 0 && p_line_coding && p_line_coding->bit_rate >= 9600 && p_line_coding->bit_rate <= 2500000) {
        // 零阻塞实时切波特率（不写 NVS Flash），保证 esptool.py 切 115200->460800/921600 握手不超时
        uart_bridge_set_baudrate_runtime(0, p_line_coding->bit_rate);
    }
}

static void on_uart_rx_for_usb(int ch_idx, const uint8_t *data, size_t len)
{
    // 注意：不能检查 tud_cdc_n_connected(0)！因为 TinyUSB 该函数要求 PC 必须拉高 DTR=1，
    // 而 esptool.py / SSCOM 等工具通信时 DTR=0，检查 connected 会直接把所有回包静默丢弃！
    if (ch_idx != 0 || !s_usb_mounted || !tud_ready()) {
        return;
    }
    size_t sent = 0;
    while (sent < len) {
        uint32_t avail = tud_cdc_n_write_available(0);
        if (avail == 0) {
            tud_cdc_n_write_flush(0);
            break;
        }
        uint32_t chunk = (uint32_t)(len - sent);
        if (chunk > avail) chunk = avail;
        uint32_t w = tud_cdc_n_write(0, data + sent, chunk);
        sent += w;
        if (w == 0) break;
    }
    tud_cdc_n_write_flush(0);
}

static void delayed_usb_reboot_task(void *arg)
{
    (void)arg;
    vTaskDelay(pdMS_TO_TICKS(450));
    esp_restart();
}

static void usb_send_packet(const uint8_t *data, uint32_t len)
{
    uint32_t sent = 0;
    while (sent < len && s_usb_mounted) {
        uint32_t w = tud_vendor_write(data + sent, len - sent);
        sent += w;
        if (sent < len) {
            tud_vendor_flush();
            vTaskDelay(1);
        }
    }
    tud_vendor_flush();
}

static void handle_usb_offline_upload(uint32_t total_size)
{
    uint8_t ack[2] = { 0x8D, 0xFF };
    uint8_t *chunk_buf = malloc(4096);
    if (!chunk_buf || !offline_flash_upload_begin(total_size)) {
        free(chunk_buf);
        usb_send_packet(ack, 2);
        return;
    }
    ack[1] = 0x00;
    usb_send_packet(ack, 2);

    uint32_t received = 0;
    bool ok = true;
    while (received < total_size && s_usb_mounted) {
        uint32_t want = total_size - received;
        if (want > 4096) want = 4096;
        uint32_t got = 0;
        int idle_ticks = 0;
        while (got < want && s_usb_mounted) {
            uint32_t avail = tud_vendor_available();
            if (avail > 0) {
                uint32_t take = want - got;
                if (take > avail) take = avail;
                uint32_t r = tud_vendor_read(chunk_buf + got, take);
                got += r;
                idle_ticks = 0;
            } else {
                xSemaphoreTake(s_vendor_rx_sem, pdMS_TO_TICKS(50));
                if (++idle_ticks > 100) { // 5s stall timeout
                    ok = false;
                    break;
                }
            }
        }
        if (!ok || got < want) { ok = false; break; }
        if (!offline_flash_upload_chunk(chunk_buf, got)) { ok = false; break; }
        received += got;

        uint8_t c_ack[2] = { 0x8E, 0x00 };
        if (received < total_size) {
            usb_send_packet(c_ack, 2);
        }
    }

    free(chunk_buf);
    bool verified = offline_flash_upload_finish(!ok);
    uint8_t done_ack[2] = { 0x8E, verified ? 0x01 : 0xFF };
    usb_send_packet(done_ack, 2);
}

static void usb_dap_task(void *arg)
{
    (void)arg;
    static uint8_t req_buf[64];
    static uint8_t resp_buf[DAP_PACKET_SIZE];
    static char info_json[384];
    static int info_len = 0;
    static char pending_ssid[33] = {0};
    static wifi_scan_item_t scan_items[20];
    static int scan_cnt = 0;

    while (1) {
        if (tud_vendor_available() == 0) {
            xSemaphoreTake(s_vendor_rx_sem, pdMS_TO_TICKS(100));
            continue;
        }

        uint32_t n = tud_vendor_read(req_buf, sizeof(req_buf));
        if (n == 0) continue;

        uint32_t resp_len = 0;
        bool trigger_reboot = false;
        // USB Full-Speed Bulk 单包固定 64 字节、队列深度 1，避免 TinyUSB 流式 FIFO 粘包
        if (req_buf[0] == 0x00 && n >= 2 && req_buf[1] == 0xFF) {
            resp_buf[0] = 0x00;
            resp_buf[1] = 0x02;
            resp_buf[2] = 64;
            resp_buf[3] = 0x00;
            resp_len = 4;
        } else if (req_buf[0] == 0x00 && n >= 2 && req_buf[1] == 0xFE) {
            resp_buf[0] = 0x00;
            resp_buf[1] = 0x01;
            resp_buf[2] = 1;
            resp_len = 3;
        } else if (req_buf[0] == 0x8A) {
            // Vendor 0x8A: 读取当前 S3 9 路 GPIO 管脚配置
            const board_pin_cfg_t *p = pin_config_get();
            resp_buf[0] = 0x8A;
            resp_buf[1] = 0x00; // OK
            resp_buf[2] = 3;    // chip_id: 3 = ESP32-S3
            resp_buf[3] = 9;    // pin count
            resp_buf[4] = (uint8_t)p->uart1_tx;
            resp_buf[5] = (uint8_t)p->uart1_rx;
            resp_buf[6] = (uint8_t)p->swd_nrst;
            resp_buf[7] = (uint8_t)p->swd_clk;
            resp_buf[8] = (uint8_t)p->swd_dio;
            resp_buf[9] = (uint8_t)p->uart2_tx;
            resp_buf[10] = (uint8_t)p->uart2_rx;
            resp_buf[11] = (uint8_t)p->uart3_tx;
            resp_buf[12] = (uint8_t)p->uart3_rx;
            resp_len = 13;
        } else if (req_buf[0] == 0x8B && n >= 11 && req_buf[1] >= 9) {
            // Vendor 0x8B: 保存新 GPIO 管脚配置到 NVS 并重启生效
            board_pin_cfg_t cfg = *pin_config_get();
            cfg.uart1_tx = (gpio_num_t)req_buf[2];
            cfg.uart1_rx = (gpio_num_t)req_buf[3];
            cfg.swd_nrst = (gpio_num_t)req_buf[4];
            cfg.swd_clk  = (gpio_num_t)req_buf[5];
            cfg.swd_dio  = (gpio_num_t)req_buf[6];
            cfg.uart2_tx = (gpio_num_t)req_buf[7];
            cfg.uart2_rx = (gpio_num_t)req_buf[8];
            cfg.uart3_tx = (gpio_num_t)req_buf[9];
            cfg.uart3_rx = (gpio_num_t)req_buf[10];
            resp_buf[0] = 0x8B;
            if (pin_config_save(&cfg) == ESP_OK) {
                resp_buf[1] = 0x00;
                trigger_reboot = true;
            } else {
                resp_buf[1] = 0xFF;
            }
            resp_len = 2;
        } else if (req_buf[0] == 0x8C) {
            // Vendor 0x8C: 分片读取离线存储 JSON 状态
            uint16_t off = (n >= 3) ? ((uint16_t)req_buf[1] | ((uint16_t)req_buf[2] << 8)) : 0;
            if (off == 0) {
                info_len = offline_flash_format_info_json(info_json, sizeof(info_json));
                if (info_len < 0) info_len = 0;
                if (info_len >= (int)sizeof(info_json)) info_len = (int)sizeof(info_json) - 1;
            }
            resp_buf[0] = 0x8C;
            resp_buf[1] = 0x00;
            resp_buf[2] = (uint8_t)(info_len & 0xFF);
            resp_buf[3] = (uint8_t)((info_len >> 8) & 0xFF);
            uint32_t take = (off < (uint16_t)info_len) ? (uint32_t)(info_len - off) : 0;
            if (take > 60) take = 60;
            if (take > 0) memcpy(resp_buf + 4, info_json + off, take);
            resp_len = 4 + take;
        } else if (req_buf[0] == 0x8D && n >= 5) {
            // Vendor 0x8D: USB 高速流式上传离线固件包 (4KB/块)
            uint32_t total = (uint32_t)req_buf[1] | ((uint32_t)req_buf[2] << 8) |
                             ((uint32_t)req_buf[3] << 16) | ((uint32_t)req_buf[4] << 24);
            handle_usb_offline_upload(total);
            continue;
        } else if (req_buf[0] == 0x8F) {
            // Vendor 0x8F: 触发脱机一键烧录
            resp_buf[0] = 0x8F;
            resp_buf[1] = offline_flash_start_async() ? 0x00 : 0xFF;
            resp_len = 2;
        } else if (req_buf[0] == 0x90) {
            // Vendor 0x90: 清空离线固件缓存
            resp_buf[0] = 0x90;
            resp_buf[1] = offline_flash_clear() ? 0x00 : 0xFF;
            resp_len = 2;
        } else if (req_buf[0] == 0x91) {
            // Vendor 0x91: 读取当前 Wi-Fi 连接状态与 SSID
            char cur_ssid[33] = {0};
            wifi_manager_get_ssid(cur_ssid, sizeof(cur_ssid));
            uint8_t slen = (uint8_t)strlen(cur_ssid);
            if (slen > 32) slen = 32;
            resp_buf[0] = 0x91;
            resp_buf[1] = 0x00;
            resp_buf[2] = wifi_manager_is_connected() ? 1 : 0;
            resp_buf[3] = slen;
            if (slen > 0) memcpy(resp_buf + 4, cur_ssid, slen);
            resp_len = 4 + slen;
        } else if (req_buf[0] == 0x92 && n >= 2) {
            // Vendor 0x92: 设置待保存的 Wi-Fi SSID (最多 32 字节)
            uint8_t slen = req_buf[1];
            if (slen > 32) slen = 32;
            if (n < (uint32_t)(2 + slen)) slen = (uint8_t)(n - 2);
            memcpy(pending_ssid, req_buf + 2, slen);
            pending_ssid[slen] = '\0';
            resp_buf[0] = 0x92;
            resp_buf[1] = (slen > 0) ? 0x00 : 0xFF;
            resp_len = 2;
        } else if (req_buf[0] == 0x93 && n >= 2) {
            // Vendor 0x93: 设置 Wi-Fi 密码并写入 NVS，延时重启连网
            uint8_t plen = req_buf[1];
            if (plen > 61) plen = 61;
            if (n < (uint32_t)(2 + plen)) plen = (uint8_t)(n - 2);
            char pass[65] = {0};
            if (plen > 0) memcpy(pass, req_buf + 2, plen);
            pass[plen] = '\0';
            resp_buf[0] = 0x93;
            if (pending_ssid[0] != '\0' && wifi_manager_save_credentials(pending_ssid, pass) == ESP_OK) {
                resp_buf[1] = 0x00;
                trigger_reboot = true;
            } else {
                resp_buf[1] = 0xFF;
            }
            resp_len = 2;
        } else if (req_buf[0] == 0x94) {
            // Vendor 0x94: 触发 S3 扫描附近 2.4GHz Wi-Fi (idx=0 触发扫描, idx=1..N 读取缓存项)
            uint8_t idx = (n >= 2) ? req_buf[1] : 0;
            if (idx == 0) {
                scan_cnt = wifi_manager_scan(scan_items, 20);
                if (scan_cnt < 0) scan_cnt = 0;
            }
            resp_buf[0] = 0x94;
            resp_buf[1] = 0x00;
            resp_buf[2] = (uint8_t)scan_cnt;
            resp_buf[3] = idx;
            if (idx < (uint8_t)scan_cnt) {
                uint8_t slen = (uint8_t)strlen(scan_items[idx].ssid);
                if (slen > 32) slen = 32;
                resp_buf[4] = (uint8_t)scan_items[idx].rssi;
                resp_buf[5] = scan_items[idx].encrypted ? 1 : 0;
                resp_buf[6] = slen;
                if (slen > 0) memcpy(resp_buf + 7, scan_items[idx].ssid, slen);
                resp_len = 7 + slen;
            } else {
                resp_buf[4] = 0;
                resp_buf[5] = 0;
                resp_buf[6] = 0;
                resp_len = 7;
            }
        } else {
            resp_len = dap_execute_command(req_buf, resp_buf);
            if (resp_len > 64) resp_len = 64;
        }

        if (resp_len > 0) {
            usb_send_packet(resp_buf, resp_len);
        }
        if (trigger_reboot) {
            xTaskCreate(delayed_usb_reboot_task, "usb_reboot", 2048, NULL, 3, NULL);
        }
    }
}

esp_err_t usb_dap_init(void)
{
    uint8_t mac[6] = {0};
    esp_read_mac(mac, ESP_MAC_WIFI_STA);
    snprintf(s_serial_str, sizeof(s_serial_str), "S3DAP%02X%02X%02X", mac[3], mac[4], mac[5]);

    s_vendor_rx_sem = xSemaphoreCreateBinary();
    if (!s_vendor_rx_sem) {
        return ESP_ERR_NO_MEM;
    }

    dap_init();

    tinyusb_config_t tusb_cfg = { 0 };
    tusb_cfg.port = TINYUSB_PORT_FULL_SPEED_0;
    tusb_cfg.task.size = 4096;
    tusb_cfg.task.priority = 5;
    tusb_cfg.task.xCoreID = 1;
    tusb_cfg.descriptor.device = &s_desc_device;
    tusb_cfg.descriptor.string = s_string_desc;
    tusb_cfg.descriptor.string_count = sizeof(s_string_desc) / sizeof(s_string_desc[0]);
    tusb_cfg.descriptor.full_speed_config = s_desc_configuration;
    tusb_cfg.event_cb = usb_event_cb;

    esp_err_t err = tinyusb_driver_install(&tusb_cfg);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "TinyUSB 初始化失败: %s", esp_err_to_name(err));
        return err;
    }

    uart_bridge_set_usb_rx_cb(on_uart_rx_for_usb);
    xTaskCreatePinnedToCore(usb_dap_task, "usb_dap", 4096, NULL, 6, NULL, 1);

    ESP_LOGI(TAG, "ESP32-S3 原生 USB 复合设备已启动 (CMSIS-DAP v2 WinUSB + CDC UART1, SN=%s)", s_serial_str);
    return ESP_OK;
}

bool usb_dap_is_mounted(void)
{
    return s_usb_mounted || tud_mounted();
}

#else

esp_err_t usb_dap_init(void)
{
    return ESP_OK;
}

bool usb_dap_is_mounted(void)
{
    return false;
}

#endif
