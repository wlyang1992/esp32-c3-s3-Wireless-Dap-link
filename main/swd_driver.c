#include "swd_driver.h"
#include "board_pins.h"
#include "pin_config.h"

#include <string.h>
#include "esp_log.h"
#include "esp_attr.h"
#include "driver/spi_master.h"
#include "driver/gpio.h"
#include "soc/spi_struct.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static const char *TAG = "swd_drv";

#define SWD_SPI_HOST        SPI2_HOST

static spi_device_handle_t s_spi_dev = NULL;
static bool s_bus_inited = false;
static uint32_t s_clock_hz = SWD_DEFAULT_CLOCK_HZ;

// 计算 32 位整数的偶校验位（1 的个数为奇数返回 1，偶数返回 0）
static inline uint32_t parity32(uint32_t v)
{
    return (uint32_t)(__builtin_parity(v));
}

// 构造 8-bit SWD Request 帧：Start(1) | APnDP | RnW | A2 | A3 | Parity | Stop(0) | Park(1)
static inline uint8_t make_swd_request_byte(uint8_t req4)
{
    uint8_t ap_ndp = (req4 >> 0) & 0x01;
    uint8_t rnw    = (req4 >> 1) & 0x01;
    uint8_t a2     = (req4 >> 2) & 0x01;
    uint8_t a3     = (req4 >> 3) & 0x01;
    uint8_t parity = ap_ndp ^ rnw ^ a2 ^ a3;

    return (uint8_t)(
        (1U << 0) |          // Start = 1
        (ap_ndp << 1) |      // APnDP
        (rnw << 2) |         // RnW
        (a2 << 3) |          // A[2]
        (a3 << 4) |          // A[3]
        (parity << 5) |      // Parity
        (0U << 6) |          // Stop = 0
        (1U << 7)            // Park = 1
    );
}

static esp_err_t add_spi_device(uint32_t clock_hz)
{
    if (clock_hz < 100000) {
        clock_hz = 100000;
    } else if (clock_hz > SWD_MAX_CLOCK_HZ) {
        clock_hz = SWD_MAX_CLOCK_HZ;
    }

    if (s_spi_dev != NULL) {
        spi_device_release_bus(s_spi_dev);
        spi_bus_remove_device(s_spi_dev);
        s_spi_dev = NULL;
    }

    /*
     * 【20MHz SWD 核心魔法】
     * 利用 ESP32-C3 硬件 SPI2 的 3-Wire 半双工 + LSB First 模式：
     * - 只用 1 根 MOSI (SWDIO) 双向收发，无需外接电阻
     * - LSB First 完美匹配 ARM SWD 低位先发协议
     * - 独占 SPI2 总线 (spi_device_acquire_bus) 跳过每次传输的驱动加锁开销，大幅提速
     */
    spi_device_interface_config_t dev_cfg = {
        .clock_speed_hz = (int)clock_hz,
        .mode = 0,                      // CPOL=0, CPHA=0（SWD 标准时序）
        .spics_io_num = -1,             // SWD 无片选线
        .queue_size = 1,
        .flags = SPI_DEVICE_3WIRE | SPI_DEVICE_HALFDUPLEX | SPI_DEVICE_BIT_LSBFIRST,
    };

    esp_err_t err = spi_bus_add_device(SWD_SPI_HOST, &dev_cfg, &s_spi_dev);
    if (err == ESP_OK) {
        spi_device_acquire_bus(s_spi_dev, portMAX_DELAY);
        // 触发一次 1-bit 虚拟传输，让 ESP-IDF 把 GPSPI2 时钟分频、LSB 和 3-Wire 寄存器全部刷入硬件
        uint8_t dummy = 0;
        spi_transaction_t t_init = {
            .length = 0,
            .rxlength = 1,
            .rx_buffer = &dummy,
        };
        spi_device_polling_transmit(s_spi_dev, &t_init);
        s_clock_hz = clock_hz;
        ESP_LOGI(TAG, "SWD 硬件 SPI2 已配置为 %lu Hz (寄存器直写极速模式)", (unsigned long)s_clock_hz);
    }
    return err;
}

esp_err_t swd_init(uint32_t clock_hz)
{
    const board_pin_cfg_t *pins = pin_config_get();

    // 1. 初始化 nRESET 引脚为开漏输出，默认释放（1 = 高阻态，由目标板上拉）
    gpio_config_t rst_cfg = {
        .pin_bit_mask = (1ULL << pins->swd_nrst),
        .mode = GPIO_MODE_INPUT_OUTPUT_OD,
        .pull_up_en = GPIO_PULLUP_ENABLE,
        .pull_down_en = GPIO_PULLDOWN_DISABLE,
        .intr_type = GPIO_INTR_DISABLE,
    };
    ESP_ERROR_CHECK(gpio_config(&rst_cfg));
    gpio_set_level(pins->swd_nrst, 1);

    // 2. 初始化硬件 SPI2 总线（关闭 DMA，直接操作 FIFO 寄存器，短包延迟最低）
    if (!s_bus_inited) {
        spi_bus_config_t bus_cfg = {
            .mosi_io_num = pins->swd_dio,
            .miso_io_num = -1,          // 3-Wire 模式不使用独立 MISO
            .sclk_io_num = pins->swd_clk,
            .quadwp_io_num = -1,
            .quadhd_io_num = -1,
            .max_transfer_sz = 64,
        };
        ESP_ERROR_CHECK(spi_bus_initialize(SWD_SPI_HOST, &bus_cfg, SPI_DMA_DISABLED));
        s_bus_inited = true;
    }

    return add_spi_device(clock_hz);
}

esp_err_t swd_set_clock(uint32_t clock_hz)
{
    if (!s_bus_inited) {
        return swd_init(clock_hz);
    }
    if (clock_hz == s_clock_hz && s_spi_dev != NULL) {
        return ESP_OK;
    }
    return add_spi_device(clock_hz);
}

uint32_t swd_get_clock(void)
{
    return s_clock_hz;
}

void swd_set_nreset(bool assert_reset)
{
    // 开漏输出：0 = 拉低复位；1 = 释放引脚
    gpio_set_level(pin_config_get()->swd_nrst, assert_reset ? 0 : 1);
}

bool swd_get_nreset(void)
{
    return gpio_get_level(pin_config_get()->swd_nrst) != 0;
}

void swd_write_bits(const uint8_t *data, uint32_t bit_count)
{
    if (!s_spi_dev || bit_count == 0) {
        return;
    }

    // 拷贝到 4 字节对齐缓冲，并在遇到 Line Reset (全 1 且非 8 倍数，如 51 bit) 时安全补足到 8 的倍数
    uint8_t aligned_buf[64] __attribute__((aligned(4)));
    uint32_t offset_bytes = 0;
    while (bit_count > 0) {
        uint32_t chunk_bits = (bit_count > 512) ? 512 : bit_count;
        uint32_t chunk_bytes = (chunk_bits + 7) / 8;
        memcpy(aligned_buf, data + offset_bytes, chunk_bytes);

        // 若是 50~55 bit 的全 1 Line Reset，直接补满最后一字节为 0xFF 并按 56 bit 发送，避开 SPI2 非 8 倍数尾数位序坑
        if (chunk_bits >= 50 && chunk_bits < 56 &&
            aligned_buf[0] == 0xFF && aligned_buf[5] == 0xFF) {
            aligned_buf[chunk_bytes - 1] = 0xFF;
            chunk_bits = chunk_bytes * 8;
        }

        spi_transaction_t t = {
            .length = chunk_bits,
            .tx_buffer = aligned_buf,
            .rxlength = 0,
            .rx_buffer = NULL,
        };
        spi_device_polling_transmit(s_spi_dev, &t);
        bit_count -= (bit_count > 512) ? 512 : bit_count;
        offset_bytes += chunk_bytes;
    }
}

void swd_read_bits(uint8_t *data, uint32_t bit_count)
{
    if (!s_spi_dev || bit_count == 0) {
        return;
    }

    uint32_t offset_bytes = 0;
    while (bit_count > 0) {
        uint32_t chunk_bits = (bit_count > 512) ? 512 : bit_count;
        spi_transaction_t t = {
            .length = 0,
            .tx_buffer = NULL,
            .rxlength = chunk_bits,
            .rx_buffer = data + offset_bytes,
        };
        spi_device_polling_transmit(s_spi_dev, &t);
        bit_count -= chunk_bits;
        offset_bytes += (chunk_bits + 7) / 8;
    }
}

/*
 * ============================================================
 * 【极速核心】IRAM 寄存器直写 GPSPI2（绕过 ESP-IDF 驱动层封装）
 * 每次传输仅需数微秒，烧录 700KB 时省下数十秒纯 CPU 开销！
 * ============================================================
 */
static inline IRAM_ATTR void spi2_fast_tx(uint32_t w0, uint32_t w1, uint32_t bits)
{
    GPSPI2.data_buf[0] = w0;
    if (bits > 32) {
        GPSPI2.data_buf[1] = w1;
    }
    GPSPI2.ms_dlen.ms_data_bitlen = bits - 1;
    GPSPI2.user.usr_mosi = 1;
    GPSPI2.user.usr_miso = 0;
    GPSPI2.cmd.update = 1;
    while (GPSPI2.cmd.update) {}
    GPSPI2.cmd.usr = 1;
    while (GPSPI2.cmd.usr) {}
}

static inline IRAM_ATTR void spi2_fast_rx(uint32_t *w0, uint32_t *w1, uint32_t bits)
{
    GPSPI2.ms_dlen.ms_data_bitlen = bits - 1;
    GPSPI2.user.usr_mosi = 0;
    GPSPI2.user.usr_miso = 1;
    GPSPI2.cmd.update = 1;
    while (GPSPI2.cmd.update) {}
    GPSPI2.cmd.usr = 1;
    while (GPSPI2.cmd.usr) {}
    if (w0) {
        *w0 = GPSPI2.data_buf[0];
    }
    if (w1 && bits > 32) {
        *w1 = GPSPI2.data_buf[1];
    }
}

uint8_t IRAM_ATTR swd_transfer(uint8_t request, uint32_t *data)
{
    if (!s_spi_dev) {
        return SWD_ACK_NO_TARGET;
    }

    uint8_t req_byte = make_swd_request_byte(request);
    bool is_read = ((request >> 1) & 0x01) != 0;

    // 1. 发送 8-bit Request 帧
    spi2_fast_tx((uint32_t)req_byte, 0, 8);

    // 2. 接收 3-bit ACK
    uint32_t ack_raw = 0;
    spi2_fast_rx(&ack_raw, NULL, 3);
    uint8_t ack = (uint8_t)(ack_raw & 0x07U);

    if (ack != SWD_ACK_OK) {
        if (ack != SWD_ACK_WAIT) {
            ESP_LOGW(TAG, "SWD 非 OK 响应: req=0x%02X, ack=0x%X", req_byte, ack);
        }
        // 高阻读 2 bit 完成 Turnaround 让目标芯片安全释放总线
        spi2_fast_rx(NULL, NULL, 2);
        return ack;
    }

    if (is_read) {
        // 3A. 读操作：接收 32-bit Data + 1-bit Parity = 33 bit
        uint32_t val = 0, w1 = 0;
        spi2_fast_rx(&val, &w1, 33);
        uint32_t rx_parity = w1 & 0x01U;

        // 补发 2-bit Idle (0) 回收总线
        spi2_fast_tx(0, 0, 2);

        if (parity32(val) != rx_parity) {
            ESP_LOGW(TAG, "SWD 读数据奇偶校验失败: val=0x%08lX, rx_p=%lu, calc_p=%lu",
                     (unsigned long)val, (unsigned long)rx_parity, (unsigned long)parity32(val));
            return SWD_ACK_NO_TARGET;
        }
        if (data) {
            *data = val;
        }
    } else {
        // 3B. 写操作：2-bit 高阻读 Turnaround + 34-bit 写 (32 Data + 1 Parity + 1 Idle)
        spi2_fast_rx(NULL, NULL, 2);

        uint32_t val = data ? *data : 0;
        uint32_t p = parity32(val);
        spi2_fast_tx(val, p, 34);
    }

    return SWD_ACK_OK;
}

bool swd_read_idcode(uint32_t *idcode)
{
    // 1. Line Reset：至少 50 个连续 '1'（发 56 bit）
    const uint8_t line_reset[7] = {0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF};
    swd_write_bits(line_reset, 56);

    // 2. JTAG-to-SWD 切换序列：0xE79E (LSB First -> 0x9E, 0xE7)
    const uint8_t jtag_to_swd[2] = {0x9E, 0xE7};
    swd_write_bits(jtag_to_swd, 16);

    // 3. 再次 Line Reset (56 bit '1') + Idle (8 bit '0')
    swd_write_bits(line_reset, 56);
    const uint8_t idle = 0x00;
    swd_write_bits(&idle, 8);

    // 4. 读 DP 寄存器 0x00 (DPIDR / IDCODE): APnDP=0, RnW=1, A[3:2]=00 -> req4 = 0x02
    uint32_t id = 0;
    uint8_t ack = swd_transfer(0x02, &id);
    if (ack == SWD_ACK_OK && id != 0 && id != 0xFFFFFFFF) {
        if (idcode) {
            *idcode = id;
        }
        return true;
    }
    return false;
}
