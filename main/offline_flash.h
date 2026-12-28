#pragma once

#include <stdbool.h>
#include <stdint.h>
#include "esp_err.h"
#include "esp_http_server.h"

#define OFFLINE_PKG_MAGIC       0x464F3343U  // "C3OF"
#define OFFLINE_PKG_VERSION     1U
#define OFFLINE_MAX_REGIONS     4U

typedef struct __attribute__((packed)) {
    uint32_t magic;
    uint32_t version;
    uint32_t total_size;
    uint32_t payload_crc32;
    uint32_t swd_freq_hz;
    uint32_t num_regions;
    uint32_t flags;             // bit0: reset_after, bit1: chip_erase
    uint32_t reserved0;
    char     target_name[48];
    char     fw_name[64];
    uint8_t  pad[112];
} offline_pkg_header_t;

typedef struct __attribute__((packed)) {
    uint32_t region_start;
    uint32_t load_addr;
    uint32_t break_ptr;
    uint32_t sp;
    uint32_t sb;
    uint32_t pc_init;
    uint32_t pc_uninit;
    uint32_t pc_erase_sector;
    uint32_t pc_erase_all;
    uint32_t pc_program_page;
    uint32_t ram_buf;
    uint32_t page_sz;
    uint32_t algo_offset;
    uint32_t algo_size;
    uint32_t sec_table_offset;
    uint32_t sec_count;
    uint32_t page_table_offset;
    uint32_t page_count;
} offline_region_desc_t;

typedef struct __attribute__((packed)) {
    uint32_t addr;
    uint32_t size;
} offline_sector_entry_t;

typedef struct __attribute__((packed)) {
    uint32_t flash_addr;
    uint32_t data_offset;
    uint32_t data_len;
} offline_page_entry_t;

/**
 * @brief Initialize offline flasher partition handle
 */
esp_err_t offline_flash_init(void);

/**
 * @brief Trigger standalone offline flashing asynchronously (safe from BOOT button or HTTP)
 */
bool offline_flash_start_async(void);

/**
 * @brief Returns true if an offline flash or upload is currently running
 */
bool offline_flash_is_busy(void);

/**
 * @brief Register /api/offline HTTP endpoints on the web console server
 */
void offline_flash_register_httpd(httpd_handle_t server);

/**
 * @brief Format /api/offline/info JSON string into dst buffer (shared by HTTP & USB)
 */
int offline_flash_format_info_json(char *dst, size_t dst_size);

/**
 * @brief Clear stored offline firmware header (shared by HTTP & USB)
 */
bool offline_flash_clear(void);

/**
 * @brief Streaming upload API for USB Bulk (begin -> write 4KB chunks -> finish)
 */
bool offline_flash_upload_begin(size_t total_size);
bool offline_flash_upload_chunk(const uint8_t *data, size_t len);
bool offline_flash_upload_finish(bool abort_upload);
