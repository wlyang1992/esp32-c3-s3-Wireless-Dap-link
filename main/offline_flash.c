#include "offline_flash.h"
#include "swd_driver.h"
#include "led_status.h"
#include "wifi_manager.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "esp_log.h"
#include "esp_timer.h"
#include "esp_partition.h"
#include "esp_rom_crc.h"
#include "esp_rom_sys.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static const char *TAG = "offline";

// Cortex-M debug & M7 cache registers
#define DHCSR_ADDR       0xE000EDF0U
#define DCRSR_ADDR       0xE000EDF4U
#define DCRDR_ADDR       0xE000EDF8U
#define DEMCR_ADDR       0xE000EDFCU
#define AIRCR_ADDR       0xE000ED0CU
#define CPUID_ADDR       0xE000ED00U
#define SCB_CCR_ADDR     0xE000ED14U
#define SCB_CCSIDR_ADDR  0xE000ED80U
#define SCB_CSSELR_ADDR  0xE000ED84U
#define SCB_ICIALLU_ADDR 0xE000EF50U
#define SCB_DCCISW_ADDR  0xE000EF74U
#define MPU_CTRL_ADDR    0xE000ED94U

#define DBGKEY           0xA05F0000U
#define C_DEBUGEN        (1U << 0)
#define C_HALT           (1U << 1)
#define S_REGRDY         (1U << 16)
#define S_HALT           (1U << 17)
#define SCB_CCR_DC_MSK   (1U << 16)
#define SCB_CCR_IC_MSK   (1U << 17)

#define REQ_DP_ABORT_W   0x00
#define REQ_DP_CTRL_W    0x04
#define REQ_DP_CTRL_R    0x06
#define REQ_DP_SELECT_W  0x08
#define REQ_DP_RDBUFF_R  0x0E
#define REQ_AP_CSW_W     0x01
#define REQ_AP_TAR_W     0x05
#define REQ_AP_DRW_W     0x0D
#define REQ_AP_DRW_R     0x0F

#define CSW_32BIT_INC    0x23000052U
#define CSW_32BIT_NOINC  0x23000042U
#define CSW_8BIT_INC     0x23000050U

static const esp_partition_t *s_part = NULL;
static volatile bool s_busy = false;
static volatile int s_progress = 0;
static volatile int s_last_ok = 0;  // 0=idle, 1=success, -1=failed
static char s_status_msg[96] = "Idle";

static uint32_t s_cached_select = 0xFFFFFFFFU;
static uint32_t s_cached_csw = 0xFFFFFFFFU;

static inline uint32_t rd_u32_le(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static bool of_swd_xfer(uint8_t req, uint32_t *val)
{
    for (int retry = 0; retry < 500; retry++) {
        uint8_t ack = swd_transfer(req, val);
        if (ack == SWD_ACK_OK) return true;
        if (ack != SWD_ACK_WAIT) {
            uint32_t clr = 0x1E;
            swd_transfer(REQ_DP_ABORT_W, &clr);
            return false;
        }
        if (retry > 4) esp_rom_delay_us(20);
    }
    return false;
}

static bool of_ap_setup(uint32_t csw)
{
    if (s_cached_select != 0) {
        uint32_t sel = 0;
        if (!of_swd_xfer(REQ_DP_SELECT_W, &sel)) return false;
        s_cached_select = 0;
    }
    if (s_cached_csw != csw) {
        uint32_t c = csw;
        if (!of_swd_xfer(REQ_AP_CSW_W, &c)) return false;
        s_cached_csw = csw;
    }
    return true;
}

static bool of_write_u32(uint32_t addr, uint32_t val)
{
    if (!of_ap_setup(CSW_32BIT_INC)) return false;
    if (!of_swd_xfer(REQ_AP_TAR_W, &addr)) return false;
    if (!of_swd_xfer(REQ_AP_DRW_W, &val)) return false;
    return of_swd_xfer(REQ_DP_RDBUFF_R, NULL);
}

static bool of_read_u32(uint32_t addr, uint32_t *out)
{
    if (!of_ap_setup(CSW_32BIT_INC)) return false;
    if (!of_swd_xfer(REQ_AP_TAR_W, &addr)) return false;
    if (!of_swd_xfer(REQ_AP_DRW_R, NULL)) return false;
    return of_swd_xfer(REQ_DP_RDBUFF_R, out);
}

static bool of_write_mem(uint32_t addr, const uint8_t *data, uint32_t size)
{
    while (size > 0 && (addr & 3U)) {
        if (!of_ap_setup(CSW_8BIT_INC)) return false;
        uint32_t a = addr;
        uint32_t w = ((uint32_t)(*data)) << ((addr & 3U) * 8U);
        if (!of_swd_xfer(REQ_AP_TAR_W, &a)) return false;
        if (!of_swd_xfer(REQ_AP_DRW_W, &w)) return false;
        addr++; data++; size--;
    }
    if (size >= 4) {
        if (!of_ap_setup(CSW_32BIT_INC)) return false;
        while (size >= 4) {
            uint32_t until_1k = 0x400U - (addr & 0x3FFU);
            uint32_t chunk = (size < until_1k) ? (size & ~3U) : (until_1k & ~3U);
            if (chunk == 0) chunk = 4;
            uint32_t a = addr;
            if (!of_swd_xfer(REQ_AP_TAR_W, &a)) return false;
            for (uint32_t i = 0; i < chunk; i += 4) {
                uint32_t w = rd_u32_le(data + i);
                if (!of_swd_xfer(REQ_AP_DRW_W, &w)) return false;
            }
            addr += chunk; data += chunk; size -= chunk;
        }
    }
    while (size > 0) {
        if (!of_ap_setup(CSW_8BIT_INC)) return false;
        uint32_t a = addr;
        uint32_t w = ((uint32_t)(*data)) << ((addr & 3U) * 8U);
        if (!of_swd_xfer(REQ_AP_TAR_W, &a)) return false;
        if (!of_swd_xfer(REQ_AP_DRW_W, &w)) return false;
        addr++; data++; size--;
    }
    return of_swd_xfer(REQ_DP_RDBUFF_R, NULL);
}

static bool of_write_reg(uint32_t idx, uint32_t val)
{
    if (!of_write_u32(DCRDR_ADDR, val)) return false;
    if (!of_write_u32(DCRSR_ADDR, idx | (1U << 16))) return false;
    for (int i = 0; i < 100; i++) {
        uint32_t d = 0;
        if (!of_read_u32(DHCSR_ADDR, &d)) return false;
        if (d & S_REGRDY) return true;
    }
    return false;
}

static bool of_read_reg(uint32_t idx, uint32_t *val)
{
    if (!of_write_u32(DCRSR_ADDR, idx)) return false;
    for (int i = 0; i < 100; i++) {
        uint32_t d = 0;
        if (!of_read_u32(DHCSR_ADDR, &d)) return false;
        if (d & S_REGRDY) return of_read_u32(DCRDR_ADDR, val);
    }
    return false;
}

static bool of_syscall(uint32_t pc, uint32_t sb, uint32_t sp, uint32_t lr,
                       uint32_t r0, uint32_t r1, uint32_t r2, uint32_t r3,
                       uint32_t timeout_ms)
{
    if (pc == 0xFFFFFFFFU || pc == 0xFFFFFFFEU) return true;
    if (!of_write_reg(0, r0)) return false;
    if (!of_write_reg(1, r1)) return false;
    if (!of_write_reg(2, r2)) return false;
    if (!of_write_reg(3, r3)) return false;
    if (!of_write_reg(9, sb)) return false;
    if (!of_write_reg(13, sp)) return false;
    if (!of_write_reg(14, lr)) return false;
    if (!of_write_reg(15, pc & ~1U)) return false;
    if (!of_write_reg(16, 0x01000000U)) return false;
    if (!of_write_u32(DHCSR_ADDR, DBGKEY | C_DEBUGEN)) return false;

    int64_t t0 = esp_timer_get_time();
    uint32_t polls = 0;
    while (1) {
        uint32_t dhcsr = 0;
        if (!of_read_u32(DHCSR_ADDR, &dhcsr)) return false;
        if (dhcsr & S_HALT) break;
        if ((esp_timer_get_time() - t0) > (int64_t)timeout_ms * 1000LL) {
            ESP_LOGE(TAG, "FlashOS timeout at PC=0x%08lX", (unsigned long)pc);
            return false;
        }
        if ((++polls & 0x3FU) == 0) vTaskDelay(1);
        else esp_rom_delay_us(50);
    }
    uint32_t ret_r0 = 1;
    if (!of_read_reg(0, &ret_r0)) return false;
    return (ret_r0 == 0);
}

static bool of_stream_part_to_ram(uint32_t part_off, uint32_t ram_addr, uint32_t size, uint8_t *buf, uint32_t buf_sz)
{
    uint32_t pos = 0;
    while (pos < size) {
        uint32_t n = size - pos;
        if (n > buf_sz) n = buf_sz;
        if (esp_partition_read(s_part, part_off + pos, buf, n) != ESP_OK) return false;
        if (!of_write_mem(ram_addr + pos, buf, n)) return false;
        pos += n;
    }
    return true;
}

static bool of_connect_and_halt(uint32_t swd_hz)
{
    s_cached_select = 0xFFFFFFFFU;
    s_cached_csw = 0xFFFFFFFFU;
    if (swd_hz < 100000) swd_hz = 100000;
    if (swd_hz > SWD_MAX_CLOCK_HZ) swd_hz = SWD_MAX_CLOCK_HZ;
    swd_set_clock(swd_hz);

    uint32_t idcode = 0;
    bool under_reset = false;
    if (!swd_read_idcode(&idcode) || idcode == 0 || idcode == 0xFFFFFFFFU) {
        // True hardware Connect-Under-Reset: hold nRESET LOW while reading IDCODE & arming VC_CORERESET
        swd_set_nreset(true);
        vTaskDelay(pdMS_TO_TICKS(20));
        if (!swd_read_idcode(&idcode) || idcode == 0 || idcode == 0xFFFFFFFFU) {
            swd_set_nreset(false);
            return false;
        }
        under_reset = true;
    }
    ESP_LOGI(TAG, "Offline SWD connected%s! IDCODE=0x%08lX @ %lu Hz",
             under_reset ? " (under-reset)" : "", (unsigned long)idcode, (unsigned long)swd_hz);

    uint32_t abort_v = 0x1E;
    of_swd_xfer(REQ_DP_ABORT_W, &abort_v);
    uint32_t ctrl = 0x50000000U;
    if (!of_swd_xfer(REQ_DP_CTRL_W, &ctrl)) { if (under_reset) swd_set_nreset(false); return false; }
    for (int i = 0; i < 50; i++) {
        uint32_t stat = 0;
        if (of_swd_xfer(REQ_DP_CTRL_R, &stat) && (stat & 0xA0000000U) == 0xA0000000U) break;
        vTaskDelay(1);
    }

    // Halt core and perform clean reset-and-halt via VC_CORERESET
    if (!of_write_u32(DHCSR_ADDR, DBGKEY | C_DEBUGEN | C_HALT)) { if (under_reset) swd_set_nreset(false); return false; }
    uint32_t demcr = 0;
    if (of_read_u32(DEMCR_ADDR, &demcr)) {
        of_write_u32(DEMCR_ADDR, demcr | 0x01000001U); // TRCENA | VC_CORERESET
        if (under_reset) {
            swd_set_nreset(false); // Release nRESET -> core halts immediately on reset vector
            vTaskDelay(pdMS_TO_TICKS(20));
        } else {
            of_write_u32(AIRCR_ADDR, 0x05FA0004U);     // SYSRESETREQ
            vTaskDelay(pdMS_TO_TICKS(30));
            s_cached_select = 0xFFFFFFFFU;
            s_cached_csw = 0xFFFFFFFFU;
            swd_read_idcode(&idcode);
            uint32_t ab = 0x1E;
            of_swd_xfer(REQ_DP_ABORT_W, &ab);
            uint32_t cs = 0x50000000U;
            of_swd_xfer(REQ_DP_CTRL_W, &cs);
        }
        for (int i = 0; i < 100; i++) {
            uint32_t dh = 0;
            if (of_read_u32(DHCSR_ADDR, &dh) && (dh & S_HALT)) break;
            vTaskDelay(pdMS_TO_TICKS(5));
        }
        of_write_u32(DEMCR_ADDR, demcr & ~1U);
    } else if (under_reset) {
        swd_set_nreset(false);
    }

    // Cortex-M7 D-Cache / I-Cache / MPU cleanup
    uint32_t cpuid = 0;
    if (of_read_u32(CPUID_ADDR, &cpuid) && (((cpuid >> 4) & 0xFFFU) == 0xC27U)) {
        uint32_t ccr = 0;
        if (of_read_u32(SCB_CCR_ADDR, &ccr)) {
            if (ccr & (SCB_CCR_DC_MSK | SCB_CCR_IC_MSK)) {
                of_write_u32(SCB_CCR_ADDR, ccr & ~(SCB_CCR_DC_MSK | SCB_CCR_IC_MSK));
            }
            if (ccr & SCB_CCR_DC_MSK) {
                if (of_write_u32(SCB_CSSELR_ADDR, 0)) {
                    uint32_t ccsidr = 0;
                    if (of_read_u32(SCB_CCSIDR_ADDR, &ccsidr)) {
                        uint32_t sets = (ccsidr >> 13) & 0x7FFFU;
                        uint32_t ways = (ccsidr >> 3) & 0x3FFU;
                        if (sets <= 511U && ways <= 3U && of_ap_setup(CSW_32BIT_NOINC)) {
                            uint32_t tar = SCB_DCCISW_ADDR;
                            if (of_swd_xfer(REQ_AP_TAR_W, &tar)) {
                                for (uint32_t s = 0; s <= sets; s++) {
                                    for (uint32_t w = 0; w <= ways; w++) {
                                        uint32_t v = (w << 30) | (s << 5);
                                        if (!of_swd_xfer(REQ_AP_DRW_W, &v)) goto done_dc;
                                    }
                                }
                                of_swd_xfer(REQ_DP_RDBUFF_R, NULL);
                            }
                        }
done_dc:
                        of_ap_setup(CSW_32BIT_INC);
                    }
                }
            }
            if (ccr & SCB_CCR_IC_MSK) of_write_u32(SCB_ICIALLU_ADDR, 0);
        }
        uint32_t mpu = 0;
        if (of_read_u32(MPU_CTRL_ADDR, &mpu) && (mpu & 1U)) {
            of_write_u32(MPU_CTRL_ADDR, 0);
        }
    }
    return true;
}

static bool of_read_header(offline_pkg_header_t *hdr)
{
    if (!s_part) return false;
    if (esp_partition_read(s_part, 0, hdr, sizeof(*hdr)) != ESP_OK) return false;
    if (hdr->magic != OFFLINE_PKG_MAGIC || hdr->version != OFFLINE_PKG_VERSION) return false;
    if (hdr->total_size <= sizeof(*hdr) || hdr->total_size > s_part->size) return false;
    if (hdr->num_regions == 0 || hdr->num_regions > OFFLINE_MAX_REGIONS) return false;
    hdr->target_name[sizeof(hdr->target_name) - 1] = '\0';
    hdr->fw_name[sizeof(hdr->fw_name) - 1] = '\0';
    return true;
}

static bool str_icontains(const char *hay, const char *needle)
{
    if (!hay || !needle) return false;
    size_t nlen = strlen(needle);
    for (const char *p = hay; *p; p++) {
        size_t i = 0;
        while (i < nlen && p[i]) {
            char a = p[i];
            char b = needle[i];
            if (a >= 'A' && a <= 'Z') a += 32;
            if (b >= 'A' && b <= 'Z') b += 32;
            if (a != b) break;
            i++;
        }
        if (i == nlen) return true;
    }
    return false;
}

static bool of_unlock_rdp_if_locked(const char *target_name, uint32_t swd_hz, bool *need_power_cycle)
{
    *need_power_cycle = false;

    if (str_icontains(target_name, "stm32h7")) {
        uint32_t optsr = 0;
        if (!of_read_u32(0x5200201CU, &optsr)) return true;
        uint8_t rdp = (uint8_t)((optsr >> 8) & 0xFFU);
        if (rdp == 0xAAU) return true;
        if (rdp == 0xCCU) {
            snprintf(s_status_msg, sizeof(s_status_msg), "STM32H7 RDP Level 2 permanent!");
            return false;
        }
        ESP_LOGW(TAG, "STM32H7 RDP=0x%02X detected -> auto-unlocking (Mass Erase)...", rdp);
        snprintf(s_status_msg, sizeof(s_status_msg), "Auto-unlocking H7 RDP...");
        of_write_u32(0x52002024U, 0x40000000U);
        uint32_t optcr = 0;
        if (!of_read_u32(0x52002018U, &optcr)) return false;
        if (optcr & 1U) {
            of_write_u32(0x52002008U, 0x08192A3BU);
            of_write_u32(0x52002008U, 0x4C5D6E7FU);
            if (!of_read_u32(0x52002018U, &optcr) || (optcr & 1U)) return false;
        }
        of_write_u32(0x52002020U, (optsr & 0xFFFF00FFU) | 0x0000AA00U);
        of_write_u32(0x52002018U, (optcr & ~1U) | 2U);
        for (int i = 0; i < 600; i++) {
            vTaskDelay(pdMS_TO_TICKS(100));
            uint32_t cur = 0;
            if (of_read_u32(0x5200201CU, &cur) && (cur & 1U) == 0) {
                return of_connect_and_halt(swd_hz);
            }
        }
        snprintf(s_status_msg, sizeof(s_status_msg), "H7 RDP unlock timeout");
        return false;
    }

    if (str_icontains(target_name, "stm32f4") || str_icontains(target_name, "stm32f2") ||
        str_icontains(target_name, "stm32f7") || str_icontains(target_name, "gd32f4")) {
        uint32_t optcr = 0;
        if (!of_read_u32(0x40023C14U, &optcr)) return true;
        uint8_t rdp = (uint8_t)((optcr >> 8) & 0xFFU);
        if (rdp == 0xAAU) return true;
        if (rdp == 0xCCU) {
            snprintf(s_status_msg, sizeof(s_status_msg), "F4/F7 RDP Level 2 permanent!");
            return false;
        }
        ESP_LOGW(TAG, "STM32F4/F7 RDP=0x%02X detected -> auto-unlocking (Mass Erase)...", rdp);
        snprintf(s_status_msg, sizeof(s_status_msg), "Auto-unlocking F4/F7 RDP...");
        if (optcr & 1U) {
            of_write_u32(0x40023C08U, 0x08192A3BU);
            of_write_u32(0x40023C08U, 0x4C5D6E7FU);
            if (!of_read_u32(0x40023C14U, &optcr) || (optcr & 1U)) return false;
        }
        of_write_u32(0x40023C14U, (optcr & 0xFFFF00FEU) | 0x0000AA02U);
        for (int i = 0; i < 450; i++) {
            vTaskDelay(pdMS_TO_TICKS(100));
            uint32_t sr = 0;
            if (of_read_u32(0x40023C0CU, &sr) && (sr & (1U << 16)) == 0) {
                return of_connect_and_halt(swd_hz);
            }
        }
        snprintf(s_status_msg, sizeof(s_status_msg), "F4/F7 RDP unlock timeout");
        return false;
    }

    if (str_icontains(target_name, "stm32g4") || str_icontains(target_name, "stm32l4") ||
        str_icontains(target_name, "stm32g0") || str_icontains(target_name, "stm32wb") ||
        str_icontains(target_name, "stm32wl")) {
        uint32_t optr = 0;
        if (!of_read_u32(0x40022020U, &optr)) return true;
        uint8_t rdp = (uint8_t)(optr & 0xFFU);
        if (rdp == 0xAAU) return true;
        if (rdp == 0xCCU) {
            snprintf(s_status_msg, sizeof(s_status_msg), "G4/L4 RDP Level 2 permanent!");
            return false;
        }
        ESP_LOGW(TAG, "STM32G4/L4 RDP=0x%02X detected -> auto-unlocking (Mass Erase)...", rdp);
        snprintf(s_status_msg, sizeof(s_status_msg), "Auto-unlocking G4/L4 RDP...");
        of_write_u32(0x40022008U, 0x45670123U);
        of_write_u32(0x40022008U, 0xCDEF89ABU);
        of_write_u32(0x4002200CU, 0x08192A3BU);
        of_write_u32(0x4002200CU, 0x4C5D6E7FU);
        uint32_t cr = 0;
        if (!of_read_u32(0x40022014U, &cr) || (cr & (1U << 30))) return false;
        of_write_u32(0x40022020U, (optr & 0xFFFFFF00U) | 0xAAU);
        of_write_u32(0x40022014U, cr | (1U << 17));
        for (int i = 0; i < 450; i++) {
            vTaskDelay(pdMS_TO_TICKS(100));
            uint32_t sr = 0;
            if (of_read_u32(0x40022010U, &sr) && (sr & (1U << 16)) == 0) {
                of_write_u32(0x40022014U, cr | (1U << 27)); // OBL_LAUNCH
                vTaskDelay(pdMS_TO_TICKS(50));
                return of_connect_and_halt(swd_hz);
            }
        }
        snprintf(s_status_msg, sizeof(s_status_msg), "G4/L4 RDP unlock timeout");
        return false;
    }

    if (str_icontains(target_name, "stm32f1") || str_icontains(target_name, "stm32f0") ||
        str_icontains(target_name, "stm32f3") || str_icontains(target_name, "gd32f1") ||
        str_icontains(target_name, "apm32f1")) {
        uint32_t obr = 0;
        if (!of_read_u32(0x4002201CU, &obr)) return true;
        if ((obr & 2U) == 0) return true; // already unlocked
        ESP_LOGW(TAG, "STM32F1/F0/F3 RDPRT=1 detected -> auto-unlocking (Mass Erase)...");
        snprintf(s_status_msg, sizeof(s_status_msg), "Auto-unlocking F1 RDP...");
        of_write_u32(0x40022004U, 0x45670123U);
        of_write_u32(0x40022004U, 0xCDEF89ABU);
        of_write_u32(0x40022008U, 0x45670123U);
        of_write_u32(0x40022008U, 0xCDEF89ABU);
        uint32_t cr = 0;
        if (!of_read_u32(0x40022010U, &cr) || (cr & 0x200U) == 0) {
            snprintf(s_status_msg, sizeof(s_status_msg), "F1 OPTWRE unlock failed");
            return false;
        }
        of_write_u32(0x4002200CU, 0x34U);
        // 1. Erase Option Bytes
        of_write_u32(0x40022010U, (cr & ~0x3FU) | 0x20U);
        of_write_u32(0x40022010U, (cr & ~0x3FU) | 0x60U);
        for (int i = 0; i < 150; i++) {
            vTaskDelay(pdMS_TO_TICKS(50));
            uint32_t sr = 0;
            if (of_read_u32(0x4002200CU, &sr) && (sr & 1U) == 0) break;
        }
        of_write_u32(0x40022010U, cr & ~0x7FU);
        of_write_u32(0x4002200CU, 0x34U);

        // 2. Write 16-bit halfword OB_RDP = 0x00A5 (0x00AA for F0/F3) using 16-bit AP CSW
        uint32_t unlock_hw = (str_icontains(target_name, "stm32f0") || str_icontains(target_name, "stm32f3")) ? 0x00AAU : 0x00A5U;
        of_write_u32(0x40022010U, (cr & ~0x3FU) | 0x10U); // OPTPG
        if (of_ap_setup(0x23000041U)) { // 16-bit no-inc CSW
            uint32_t ob_addr = 0x1FFFF800U;
            of_swd_xfer(REQ_AP_TAR_W, &ob_addr);
            of_swd_xfer(REQ_AP_DRW_W, &unlock_hw);
            of_swd_xfer(REQ_DP_RDBUFF_R, NULL);
            of_ap_setup(CSW_32BIT_INC);
        }
        for (int i = 0; i < 300; i++) {
            vTaskDelay(pdMS_TO_TICKS(100));
            uint32_t sr = 0;
            if (of_read_u32(0x4002200CU, &sr) && (sr & 1U) == 0) break;
        }
        of_write_u32(0x40022010U, cr & ~0x7FU);

        // 3. Hardware nRESET pulse & re-connect to see if Option Bytes latched
        swd_set_nreset(true);
        vTaskDelay(pdMS_TO_TICKS(40));
        swd_set_nreset(false);
        vTaskDelay(pdMS_TO_TICKS(30));
        if (!of_connect_and_halt(swd_hz)) return false;

        uint32_t new_obr = 0;
        if (of_read_u32(0x4002201CU, &new_obr) && (new_obr & 2U) == 0) {
            ESP_LOGI(TAG, "STM32F1 RDP unlocked & latched via nRESET! Continuing flash...");
            return true;
        }
        *need_power_cycle = true;
        snprintf(s_status_msg, sizeof(s_status_msg), "F1 unlocked! Power-cycle target & press BOOT");
        ESP_LOGW(TAG, "STM32F1 OB_RDP=0xA5 written, but chip requires Power-Cycle to latch RDPRT=0!");
        return false;
    }

    return true;
}

static bool of_enable_rdp_level1(const char *target_name)
{
    if (str_icontains(target_name, "stm32h7")) {
        uint32_t optcr = 0, optsr = 0;
        if (!of_read_u32(0x5200201CU, &optsr)) return false;
        if (((optsr >> 8) & 0xFFU) != 0xAAU) return true; // already locked
        of_write_u32(0x52002024U, 0x40000000U); // clear OPTCHANGEERR
        if (!of_read_u32(0x52002018U, &optcr)) return false;
        if (optcr & 1U) {
            of_write_u32(0x52002008U, 0x08192A3BU);
            of_write_u32(0x52002008U, 0x4C5D6E7FU);
            if (!of_read_u32(0x52002018U, &optcr) || (optcr & 1U)) return false;
        }
        uint32_t new_optsr = (optsr & 0xFFFF00FFU) | 0x00005500U; // RDP Level 1 = 0x55
        of_write_u32(0x52002020U, new_optsr);
        of_write_u32(0x52002018U, (optcr & ~1U) | 2U); // OPTSTART
        for (int i = 0; i < 100; i++) {
            vTaskDelay(pdMS_TO_TICKS(50));
            uint32_t cur = 0;
            if (of_read_u32(0x5200201CU, &cur) && (cur & 1U) == 0) return true;
        }
        return false;
    }
    if (str_icontains(target_name, "stm32f4") || str_icontains(target_name, "stm32f2") ||
        str_icontains(target_name, "stm32f7") || str_icontains(target_name, "gd32f4")) {
        uint32_t optcr = 0;
        if (!of_read_u32(0x40023C14U, &optcr)) return false;
        if (((optcr >> 8) & 0xFFU) != 0xAAU) return true;
        if (optcr & 1U) {
            of_write_u32(0x40023C08U, 0x08192A3BU);
            of_write_u32(0x40023C08U, 0x4C5D6E7FU);
            if (!of_read_u32(0x40023C14U, &optcr) || (optcr & 1U)) return false;
        }
        uint32_t new_optcr = (optcr & 0xFFFF00FEU) | 0x00005502U; // RDP=0x55 | OPTSTRT
        of_write_u32(0x40023C14U, new_optcr);
        for (int i = 0; i < 100; i++) {
            vTaskDelay(pdMS_TO_TICKS(50));
            uint32_t sr = 0;
            if (of_read_u32(0x40023C0CU, &sr) && (sr & (1U << 16)) == 0) return true;
        }
        return false;
    }
    if (str_icontains(target_name, "stm32f1") || str_icontains(target_name, "stm32f0") ||
        str_icontains(target_name, "stm32f3") || str_icontains(target_name, "gd32f1") ||
        str_icontains(target_name, "apm32f1")) {
        uint32_t obr = 0, cr = 0;
        if (!of_read_u32(0x4002201CU, &obr)) return false;
        if (obr & 2U) return true; // already RDPRT=1
        of_write_u32(0x40022004U, 0x45670123U);
        of_write_u32(0x40022004U, 0xCDEF89ABU);
        of_write_u32(0x40022008U, 0x45670123U);
        of_write_u32(0x40022008U, 0xCDEF89ABU);
        if (!of_read_u32(0x40022010U, &cr) || (cr & 0x200U) == 0) return false;
        of_write_u32(0x4002200CU, 0x34U); // clear SR flags
        // Erase Option Bytes -> OB_RDP becomes 0xFFFF (!= 0x5AA5), enabling RDP Level 1
        of_write_u32(0x40022010U, (cr & ~0x3FU) | 0x20U); // OPTER
        of_write_u32(0x40022010U, (cr & ~0x3FU) | 0x60U); // OPTER | STRT
        for (int i = 0; i < 100; i++) {
            vTaskDelay(pdMS_TO_TICKS(50));
            uint32_t sr = 0;
            if (of_read_u32(0x4002200CU, &sr) && (sr & 1U) == 0) {
                of_write_u32(0x40022010U, cr & ~0x7FU);
                return true;
            }
        }
        return false;
    }
    if (str_icontains(target_name, "stm32g4") || str_icontains(target_name, "stm32l4") ||
        str_icontains(target_name, "stm32g0") || str_icontains(target_name, "stm32wb") ||
        str_icontains(target_name, "stm32wl")) {
        uint32_t optr = 0, cr = 0;
        if (!of_read_u32(0x40022020U, &optr)) return false;
        if ((optr & 0xFFU) != 0xAAU) return true;
        of_write_u32(0x40022008U, 0x45670123U);
        of_write_u32(0x40022008U, 0xCDEF89ABU);
        of_write_u32(0x4002200CU, 0x08192A3BU);
        of_write_u32(0x4002200CU, 0x4C5D6E7FU);
        if (!of_read_u32(0x40022014U, &cr) || (cr & (1U << 30))) return false;
        of_write_u32(0x40022020U, (optr & 0xFFFFFF00U) | 0x55U); // RDP Level 1 = 0x55
        of_write_u32(0x40022014U, cr | (1U << 17)); // OPTSTRT
        for (int i = 0; i < 100; i++) {
            vTaskDelay(pdMS_TO_TICKS(50));
            uint32_t sr = 0;
            if (of_read_u32(0x40022010U, &sr) && (sr & (1U << 16)) == 0) {
                of_write_u32(0x40022014U, cr | (1U << 27)); // OBL_LAUNCH
                return true;
            }
        }
        return false;
    }
    return false;
}

static void offline_flash_task(void *arg)
{
    offline_pkg_header_t hdr;
    offline_region_desc_t regs[OFFLINE_MAX_REGIONS];
    uint8_t *io_buf = malloc(4096);
    bool ok = false;
    uint32_t first_addr = 0;
    uint32_t total_pages = 0, done_pages = 0;
    uint32_t total_secs = 0, done_secs = 0;
    int64_t t_start = esp_timer_get_time();

    // 1. 按下 BOOT 触发后：慢闪 1 秒提示准备开始
    led_status_set_offline(LED_STATE_OFF, true);
    vTaskDelay(pdMS_TO_TICKS(500));
    led_status_set_offline(LED_STATE_CONNECTED, true);
    vTaskDelay(pdMS_TO_TICKS(500));

    // 2. 开始烧写：每 250ms 切换一次快速闪动
    led_status_set_offline(LED_STATE_OFFLINE_FLASH, true);
    s_progress = 1;
    s_last_ok = 0;
    snprintf(s_status_msg, sizeof(s_status_msg), "Starting...");

    if (!io_buf) {
        snprintf(s_status_msg, sizeof(s_status_msg), "Out of memory");
        goto finish;
    }
    if (!of_read_header(&hdr)) {
        snprintf(s_status_msg, sizeof(s_status_msg), "No offline firmware stored");
        goto finish;
    }
    if (esp_partition_read(s_part, sizeof(hdr), regs, hdr.num_regions * sizeof(offline_region_desc_t)) != ESP_OK) {
        snprintf(s_status_msg, sizeof(s_status_msg), "Read region table failed");
        goto finish;
    }
    for (uint32_t r = 0; r < hdr.num_regions; r++) {
        total_secs += regs[r].sec_count;
        total_pages += regs[r].page_count;
    }

    snprintf(s_status_msg, sizeof(s_status_msg), "Connecting SWD...");
    if (!of_connect_and_halt(hdr.swd_freq_hz)) {
        snprintf(s_status_msg, sizeof(s_status_msg), "Target SWD not detected");
        goto finish;
    }

    // Auto-unlock RDP Level 1 before flashing if target chip is currently locked
    {
        bool need_pwr = false;
        if (!of_unlock_rdp_if_locked(hdr.target_name, hdr.swd_freq_hz, &need_pwr)) {
            goto finish;
        }
    }

    // Phase 1: Erase all regions (progress 5% -> 35%)
    for (uint32_t r = 0; r < hdr.num_regions; r++) {
        const offline_region_desc_t *rg = &regs[r];
        snprintf(s_status_msg, sizeof(s_status_msg), "Erasing Bank %lu...", (unsigned long)(r + 1));
        if (!of_stream_part_to_ram(rg->algo_offset, rg->load_addr, rg->algo_size, io_buf, 4096)) {
            snprintf(s_status_msg, sizeof(s_status_msg), "Load FlashOS algo failed");
            goto finish;
        }
        if (!of_syscall(rg->pc_init, rg->sb, rg->sp, rg->break_ptr, rg->region_start, 0, 1, 0, 6000)) {
            snprintf(s_status_msg, sizeof(s_status_msg), "FlashOS Init(Erase) failed");
            goto finish;
        }
        if ((hdr.flags & 2U) && rg->pc_erase_all != 0xFFFFFFFFU) {
            if (!of_syscall(rg->pc_erase_all, rg->sb, rg->sp, rg->break_ptr, 0, 0, 0, 0, 30000)) {
                snprintf(s_status_msg, sizeof(s_status_msg), "Chip erase failed");
                goto finish;
            }
            done_secs += rg->sec_count;
            s_progress = 35;
        } else {
            for (uint32_t s = 0; s < rg->sec_count; s++) {
                offline_sector_entry_t se;
                if (esp_partition_read(s_part, rg->sec_table_offset + s * sizeof(se), &se, sizeof(se)) != ESP_OK) {
                    snprintf(s_status_msg, sizeof(s_status_msg), "Read sector table failed");
                    goto finish;
                }
                if (!of_syscall(rg->pc_erase_sector, rg->sb, rg->sp, rg->break_ptr, se.addr, 0, 0, 0, 8000)) {
                    snprintf(s_status_msg, sizeof(s_status_msg), "Erase sector 0x%08lX failed", (unsigned long)se.addr);
                    goto finish;
                }
                done_secs++;
                s_progress = 5 + (int)((done_secs * 30U) / (total_secs ? total_secs : 1U));
            }
        }
        of_syscall(rg->pc_uninit, rg->sb, rg->sp, rg->break_ptr, 1, 0, 0, 0, 3000);
    }

    // Phase 2: Program all regions (progress 35% -> 98%)
    for (uint32_t r = 0; r < hdr.num_regions; r++) {
        const offline_region_desc_t *rg = &regs[r];
        snprintf(s_status_msg, sizeof(s_status_msg), "Programming Bank %lu...", (unsigned long)(r + 1));
        if (!of_stream_part_to_ram(rg->algo_offset, rg->load_addr, rg->algo_size, io_buf, 4096)) {
            snprintf(s_status_msg, sizeof(s_status_msg), "Load FlashOS algo failed");
            goto finish;
        }
        if (!of_syscall(rg->pc_init, rg->sb, rg->sp, rg->break_ptr, rg->region_start, 0, 2, 0, 6000)) {
            snprintf(s_status_msg, sizeof(s_status_msg), "FlashOS Init(Prog) failed");
            goto finish;
        }
        for (uint32_t p = 0; p < rg->page_count; p++) {
            offline_page_entry_t pe;
            if (esp_partition_read(s_part, rg->page_table_offset + p * sizeof(pe), &pe, sizeof(pe)) != ESP_OK) {
                snprintf(s_status_msg, sizeof(s_status_msg), "Read page table failed");
                goto finish;
            }
            if (first_addr == 0) first_addr = pe.flash_addr;
            if (!of_stream_part_to_ram(pe.data_offset, rg->ram_buf, pe.data_len, io_buf, 4096)) {
                snprintf(s_status_msg, sizeof(s_status_msg), "SWD RAM upload failed @ 0x%08lX", (unsigned long)pe.flash_addr);
                goto finish;
            }
            if (!of_syscall(rg->pc_program_page, rg->sb, rg->sp, rg->break_ptr,
                            pe.flash_addr, pe.data_len, rg->ram_buf, 0, 8000)) {
                snprintf(s_status_msg, sizeof(s_status_msg), "ProgramPage failed @ 0x%08lX", (unsigned long)pe.flash_addr);
                goto finish;
            }
            done_pages++;
            s_progress = 35 + (int)((done_pages * 63U) / (total_pages ? total_pages : 1U));
        }
        of_syscall(rg->pc_uninit, rg->sb, rg->sp, rg->break_ptr, 2, 0, 0, 0, 3000);
    }

    // Verify first word & optional RDP Level 1 lock & reset target
    if (first_addr != 0) {
        uint32_t w0 = 0xFFFFFFFFU;
        if (of_read_u32(first_addr, &w0) && w0 == 0xFFFFFFFFU) {
            snprintf(s_status_msg, sizeof(s_status_msg), "Verify failed: [0x%08lX]=0xFFFFFFFF", (unsigned long)first_addr);
            goto finish;
        }
    }

    if (hdr.flags & 4U) {
        snprintf(s_status_msg, sizeof(s_status_msg), "Enabling RDP Level 1...");
        if (!of_enable_rdp_level1(hdr.target_name)) {
            snprintf(s_status_msg, sizeof(s_status_msg), "Enable RDP Level 1 failed");
            goto finish;
        }
        ESP_LOGI(TAG, "RDP Level 1 enabled on %s!", hdr.target_name);
    }

    // 离线烧录完成后强制干净退出调试并触发软+硬复位，确保目标程序立即运行
    // 1. 关闭 VC_CORERESET 与 C_DEBUGEN/C_HALT，防止复位后停在向量表
    of_write_u32(DEMCR_ADDR, 0x00000000U);
    of_write_u32(DHCSR_ADDR, DBGKEY);
    // 2. 触发内核软复位 SYSRESETREQ（兼容未接 nRESET 线的 2 线 SWD）
    of_write_u32(AIRCR_ADDR, 0x05FA0004U);
    vTaskDelay(pdMS_TO_TICKS(10));
    // 3. 关闭 DP 调试域电源 (CSYSPWRUPREQ=0, CDBGPWRUPREQ=0) 并发送空闲时钟，彻底断开调试态
    //    （对 STM32H7/F4/F1 开启 RDP Level 1 后的正常启动至关重要！）
    {
        uint32_t dp_off = 0x00000000U;
        of_swd_xfer(REQ_DP_CTRL_W, &dp_off);
        uint8_t idle_zero[2] = { 0x00, 0x00 };
        swd_write_bits(idle_zero, 16);
    }
    // 4. 触发硬件 nRESET 复位脉冲 (60ms 低电平 -> 释放高阻)
    swd_set_nreset(true);
    vTaskDelay(pdMS_TO_TICKS(60));
    swd_set_nreset(false);
    ESP_LOGI(TAG, "Target cleanly detached & reset (SYSRESETREQ + DP power-down + nRESET 60ms)");

    ok = true;
    s_progress = 100;
    {
        float sec = (float)(esp_timer_get_time() - t_start) / 1000000.0f;
        snprintf(s_status_msg, sizeof(s_status_msg), "OK%s %.1fs (%s)", (hdr.flags & 4U) ? "+RDP" : "!", sec, hdr.fw_name);
        ESP_LOGI(TAG, "=== OFFLINE FLASH SUCCESS in %.2fs! (%s -> %s%s) ===",
                 sec, hdr.fw_name, hdr.target_name, (hdr.flags & 4U) ? " +RDP1" : "");
    }

finish:
    if (!ok) {
        ESP_LOGE(TAG, "=== OFFLINE FLASH FAILED: %s ===", s_status_msg);
    }
    s_last_ok = ok ? 1 : -1;
    free(io_buf);
    s_busy = false;
    // 3. 烧录成功 -> 常亮；烧录失败 -> 长灭（保持状态直到下次按键触发）
    led_status_set_offline(ok ? LED_STATE_CONNECTED : LED_STATE_OFF, true);
    vTaskDelete(NULL);
}

bool offline_flash_is_busy(void)
{
    return s_busy;
}

bool offline_flash_start_async(void)
{
    if (s_busy || !s_part) return false;
    offline_pkg_header_t hdr;
    if (!of_read_header(&hdr)) {
        ESP_LOGW(TAG, "No valid offline firmware stored in partition");
        return false;
    }
    s_busy = true;
    s_progress = 0;
    if (xTaskCreate(offline_flash_task, "offline_fl", 6144, NULL, 5, NULL) != pdPASS) {
        s_busy = false;
        return false;
    }
    return true;
}

int offline_flash_format_info_json(char *dst, size_t dst_size)
{
    offline_pkg_header_t hdr;
    bool has = of_read_header(&hdr);
    if (has) {
        return snprintf(dst, dst_size,
                 "{\"has_pkg\":true,\"target\":\"%s\",\"fw_name\":\"%s\",\"total_size\":%lu,"
                 "\"part_size\":%lu,\"swd_hz\":%lu,\"regions\":%lu,\"busy\":%s,\"progress\":%d,"
                 "\"last_ok\":%d,\"status\":\"%s\"}",
                 hdr.target_name, hdr.fw_name, (unsigned long)hdr.total_size,
                 (unsigned long)(s_part ? s_part->size : 0), (unsigned long)hdr.swd_freq_hz,
                 (unsigned long)hdr.num_regions, s_busy ? "true" : "false", (int)s_progress,
                 (int)s_last_ok, s_status_msg);
    } else {
        return snprintf(dst, dst_size,
                 "{\"has_pkg\":false,\"part_size\":%lu,\"busy\":%s,\"progress\":%d,\"last_ok\":%d,\"status\":\"%s\"}",
                 (unsigned long)(s_part ? s_part->size : 0), s_busy ? "true" : "false",
                 (int)s_progress, (int)s_last_ok, s_status_msg);
    }
}

bool offline_flash_clear(void)
{
    if (s_busy || !s_part) return false;
    bool ok = (esp_partition_erase_range(s_part, 0, 4096) == ESP_OK);
    if (ok) {
        snprintf(s_status_msg, sizeof(s_status_msg), "Cleared");
        s_progress = 0;
    }
    return ok;
}

static struct {
    bool active;
    size_t total;
    size_t received;
    size_t erased_up_to;
    uint32_t crc;
    offline_pkg_header_t hdr;
} s_up;

bool offline_flash_upload_begin(size_t total_size)
{
    if (s_busy || !s_part) return false;
    if (total_size <= sizeof(offline_pkg_header_t) || total_size > s_part->size) return false;
    memset(&s_up, 0, sizeof(s_up));
    s_up.active = true;
    s_up.total = total_size;
    s_busy = true;
    s_progress = 0;
    snprintf(s_status_msg, sizeof(s_status_msg), "Uploading (USB)...");
    led_status_set(LED_STATE_ACTIVE);
    return true;
}

bool offline_flash_upload_chunk(const uint8_t *data, size_t len)
{
    if (!s_up.active || !data || len == 0 || s_up.received + len > s_up.total) return false;
    while (s_up.erased_up_to < s_up.received + len) {
        if (esp_partition_erase_range(s_part, s_up.erased_up_to, 4096) != ESP_OK) return false;
        s_up.erased_up_to += 4096;
    }
    if (esp_partition_write(s_part, s_up.received, data, len) != ESP_OK) return false;

    if (s_up.received == 0 && len >= sizeof(s_up.hdr)) {
        memcpy(&s_up.hdr, data, sizeof(s_up.hdr));
        if (len > sizeof(s_up.hdr)) {
            s_up.crc = esp_rom_crc32_le(s_up.crc, data + sizeof(s_up.hdr), len - sizeof(s_up.hdr));
        }
    } else if (s_up.received >= sizeof(s_up.hdr)) {
        s_up.crc = esp_rom_crc32_le(s_up.crc, data, len);
    } else {
        for (size_t i = 0; i < len; i++) {
            size_t abs_pos = s_up.received + i;
            if (abs_pos < sizeof(s_up.hdr)) ((uint8_t *)&s_up.hdr)[abs_pos] = data[i];
            else s_up.crc = esp_rom_crc32_le(s_up.crc, &data[i], 1);
        }
    }
    s_up.received += len;
    s_progress = (int)((s_up.received * 100U) / s_up.total);
    return true;
}

bool offline_flash_upload_finish(bool abort_upload)
{
    if (!s_up.active) return false;
    bool ok = (!abort_upload &&
               s_up.received == s_up.total &&
               s_up.hdr.magic == OFFLINE_PKG_MAGIC &&
               s_up.hdr.total_size == s_up.total &&
               s_up.crc == s_up.hdr.payload_crc32);
    if (!ok) {
        esp_partition_erase_range(s_part, 0, 4096);
        snprintf(s_status_msg, sizeof(s_status_msg), "Upload failed");
    } else {
        snprintf(s_status_msg, sizeof(s_status_msg), "Ready (%s)", s_up.hdr.fw_name);
        ESP_LOGI(TAG, "USB Offline package saved! target=%s fw=%s size=%lu B CRC=0x%08lX",
                 s_up.hdr.target_name, s_up.hdr.fw_name, (unsigned long)s_up.total, (unsigned long)s_up.crc);
    }
    s_up.active = false;
    s_busy = false;
    led_status_set(wifi_manager_is_connected() ? LED_STATE_CONNECTED : LED_STATE_CONNECTING);
    return ok;
}

static esp_err_t offline_info_handler(httpd_req_t *req)
{
    char buf[384];
    offline_flash_format_info_json(buf, sizeof(buf));
    httpd_resp_set_type(req, "application/json");
    return httpd_resp_send(req, buf, HTTPD_RESP_USE_STRLEN);
}

static esp_err_t offline_upload_handler(httpd_req_t *req)
{
    if (s_busy || !s_part) {
        httpd_resp_set_status(req, "409 Conflict");
        return httpd_resp_send(req, "{\"ok\":false,\"err\":\"Busy or no partition\"}", HTTPD_RESP_USE_STRLEN);
    }
    size_t total = req->content_len;
    if (total <= sizeof(offline_pkg_header_t) || total > s_part->size) {
        httpd_resp_set_status(req, "400 Bad Request");
        return httpd_resp_send(req, "{\"ok\":false,\"err\":\"Invalid size (max 2.75 MB)\"}", HTTPD_RESP_USE_STRLEN);
    }

    uint8_t *buf = malloc(4096);
    if (!buf) {
        httpd_resp_set_status(req, "500 Internal Server Error");
        return httpd_resp_send(req, "{\"ok\":false,\"err\":\"OOM\"}", HTTPD_RESP_USE_STRLEN);
    }

    s_busy = true;
    s_progress = 0;
    snprintf(s_status_msg, sizeof(s_status_msg), "Uploading...");
    led_status_set(LED_STATE_ACTIVE);

    size_t received = 0;
    size_t erased_up_to = 0;
    uint32_t crc = 0;
    offline_pkg_header_t hdr;
    memset(&hdr, 0, sizeof(hdr));
    bool ok = true;

    while (received < total) {
        size_t want = total - received;
        if (want > 4096) want = 4096;
        // Read a full chunk (or remaining bytes) with bounded timeout so httpd can never deadlock
        size_t got = 0;
        int timeouts = 0;
        while (got < want) {
            int n = httpd_req_recv(req, (char *)(buf + got), want - got);
            if (n == HTTPD_SOCK_ERR_TIMEOUT) {
                if (++timeouts > 2) { ok = false; break; }
                continue;
            }
            if (n <= 0) { ok = false; break; }
            timeouts = 0;
            got += (size_t)n;
        }
        if (!ok) break;

        // Erase needed 4KB flash sectors lazily
        while (erased_up_to < received + got) {
            if (esp_partition_erase_range(s_part, erased_up_to, 4096) != ESP_OK) {
                ok = false;
                break;
            }
            erased_up_to += 4096;
        }
        if (!ok) break;

        if (esp_partition_write(s_part, received, buf, got) != ESP_OK) {
            ok = false;
            break;
        }
        // Yield briefly every 16KB so lwIP/Wi-Fi tasks can process TCP ACKs cleanly
        if ((received & 0x3FFFU) == 0) {
            vTaskDelay(1);
        }

        // Capture header & compute CRC32 on payload [256 .. total)
        if (received == 0 && got >= sizeof(hdr)) {
            memcpy(&hdr, buf, sizeof(hdr));
            if (got > sizeof(hdr)) {
                crc = esp_rom_crc32_le(crc, buf + sizeof(hdr), got - sizeof(hdr));
            }
        } else if (received >= sizeof(hdr)) {
            crc = esp_rom_crc32_le(crc, buf, got);
        } else {
            // Spanned header boundary
            for (size_t i = 0; i < got; i++) {
                size_t abs_pos = received + i;
                if (abs_pos < sizeof(hdr)) ((uint8_t *)&hdr)[abs_pos] = buf[i];
                else crc = esp_rom_crc32_le(crc, &buf[i], 1);
            }
        }

        received += got;
        s_progress = (int)((received * 100U) / total);
    }

    free(buf);

    if (ok) {
        if (hdr.magic != OFFLINE_PKG_MAGIC || hdr.total_size != total || crc != hdr.payload_crc32) {
            ESP_LOGE(TAG, "Upload verify failed! magic=0x%08lX size=%lu/%lu crc=0x%08lX/0x%08lX",
                     (unsigned long)hdr.magic, (unsigned long)hdr.total_size, (unsigned long)total,
                     (unsigned long)crc, (unsigned long)hdr.payload_crc32);
            esp_partition_erase_range(s_part, 0, 4096);
            ok = false;
        }
    } else {
        esp_partition_erase_range(s_part, 0, 4096);
    }

    s_busy = false;
    led_status_set(wifi_manager_is_connected() ? LED_STATE_CONNECTED : LED_STATE_CONNECTING);

    httpd_resp_set_type(req, "application/json");
    if (ok) {
        snprintf(s_status_msg, sizeof(s_status_msg), "Ready (%s)", hdr.fw_name);
        ESP_LOGI(TAG, "Offline package saved! target=%s fw=%s size=%lu B CRC=0x%08lX",
                 hdr.target_name, hdr.fw_name, (unsigned long)total, (unsigned long)crc);
        return httpd_resp_send(req, "{\"ok\":true}", HTTPD_RESP_USE_STRLEN);
    } else {
        snprintf(s_status_msg, sizeof(s_status_msg), "Upload failed");
        httpd_resp_set_status(req, "400 Bad Request");
        return httpd_resp_send(req, "{\"ok\":false,\"err\":\"CRC or write failed\"}", HTTPD_RESP_USE_STRLEN);
    }
}

static esp_err_t offline_flash_post_handler(httpd_req_t *req)
{
    bool started = offline_flash_start_async();
    httpd_resp_set_type(req, "application/json");
    return httpd_resp_send(req, started ? "{\"ok\":true}" : "{\"ok\":false}", HTTPD_RESP_USE_STRLEN);
}

static esp_err_t offline_erase_post_handler(httpd_req_t *req)
{
    bool ok = offline_flash_clear();
    httpd_resp_set_type(req, "application/json");
    return httpd_resp_send(req, ok ? "{\"ok\":true}" : "{\"ok\":false}", HTTPD_RESP_USE_STRLEN);
}

esp_err_t offline_flash_init(void)
{
    s_part = esp_partition_find_first(ESP_PARTITION_TYPE_DATA, 0x40, "offline");
    if (!s_part) {
        ESP_LOGW(TAG, "Partition 'offline' not found! Offline programmer disabled.");
        return ESP_ERR_NOT_FOUND;
    }
    offline_pkg_header_t hdr;
    if (of_read_header(&hdr)) {
        snprintf(s_status_msg, sizeof(s_status_msg), "Ready (%s)", hdr.fw_name);
        ESP_LOGI(TAG, "Offline Flasher ready (%.2f MB) | Stored: %s (%s, %lu B)",
                 s_part->size / 1048576.0f, hdr.fw_name, hdr.target_name, (unsigned long)hdr.total_size);
    } else {
        snprintf(s_status_msg, sizeof(s_status_msg), "Empty");
        ESP_LOGI(TAG, "Offline Flasher ready (%.2f MB partition, empty)", s_part->size / 1048576.0f);
    }
    return ESP_OK;
}

void offline_flash_register_httpd(httpd_handle_t server)
{
    const httpd_uri_t u_info   = { .uri = "/api/offline/info",   .method = HTTP_GET,  .handler = offline_info_handler };
    const httpd_uri_t u_upload = { .uri = "/api/offline/upload", .method = HTTP_POST, .handler = offline_upload_handler };
    const httpd_uri_t u_flash  = { .uri = "/api/offline/flash",  .method = HTTP_POST, .handler = offline_flash_post_handler };
    const httpd_uri_t u_erase  = { .uri = "/api/offline/erase",  .method = HTTP_POST, .handler = offline_erase_post_handler };
    httpd_register_uri_handler(server, &u_info);
    httpd_register_uri_handler(server, &u_upload);
    httpd_register_uri_handler(server, &u_flash);
    httpd_register_uri_handler(server, &u_erase);
}
