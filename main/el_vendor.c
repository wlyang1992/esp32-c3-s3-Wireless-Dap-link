#include "el_vendor.h"
#include "swd_driver.h"
#include "cmsis_dap.h"

#include <string.h>
#include <stddef.h>
#include "esp_log.h"
#include "esp_timer.h"
#include "esp_rom_sys.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "lwip/def.h"

static const char *TAG = "el_vendor";

// elaphureLink Vendor 命令类型
#define EL_CAPABILITY                   0x00
#define EL_NATIVE_COMMAND_PASSTHROUGH   0x01
#define EL_VENDOR_SCOPE_ENTER           0x02
#define EL_VENDOR_SCOPE_EXIT            0x03
#define EL_FLASHOS_LOAD_ALGORITHM       0x04
#define EL_FLASHOS_EXECUTE_FUNCTION     0x05
#define EL_FLASHOS_ERASE_SECTOR         0x06
#define EL_FLASHOS_PROGRAM_PAGE         0x07
#define EL_OUTSTANDING_CONFIGURE        0x08

#define EL_VENDOR_STATUS_OK             0x00
#define EL_VENDOR_STATUS_FAILED         0x01
#define EL_MAX_OUTSTANDING_WINDOW       4

#define EL_LOAD_ALGORITHM_DESCRIPTION_PRESENT   0x00000080U
#define EL_LOAD_ALGORITHM_LAST_DATA             0x00000040U
#define EL_LOAD_ALGORITHM_FLAGS_RESERVED        0xFFFFFF3FU
#define EL_PROGRAM_PAGE_LAST_DATA               0x80U
#define EL_PROGRAM_PAGE_FLAGS_RESERVED          0x7FU

// 支持全部 9 项能力 (0..8): byte0 = 0xFF (bit7..0 = cmd 0..7), byte1 = 0x80 (bit7 = cmd 8)
static const uint8_t k_capability_response[] = {
    EL_VENDOR_STATUS_OK, 0x00, 0x03, 0x00, 0xFF, 0x80
};

// Cortex-M 调试核心寄存器与 Cortex-M7 Cache 维护寄存器
#define DHCSR_ADDR      0xE000EDF0U
#define DCRSR_ADDR      0xE000EDF4U
#define DCRDR_ADDR      0xE000EDF8U
#define CPUID_ADDR      0xE000ED00U
#define SCB_CCR_ADDR    0xE000ED14U
#define SCB_CCSIDR_ADDR 0xE000ED80U
#define SCB_CSSELR_ADDR 0xE000ED84U
#define SCB_ICIALLU_ADDR 0xE000EF50U
#define SCB_DCCISW_ADDR 0xE000EF74U
#define MPU_CTRL_ADDR   0xE000ED94U
#define DBGKEY          0xA05F0000U
#define C_DEBUGEN       (1U << 0)
#define C_HALT          (1U << 1)
#define S_REGRDY        (1U << 16)
#define S_HALT          (1U << 17)
#define SCB_CCR_DC_MSK  (1U << 16)
#define SCB_CCR_IC_MSK  (1U << 17)

// SWD DP / MEM-AP 请求码
#define REQ_DP_ABORT_W  0x00
#define REQ_DP_SELECT_W 0x08
#define REQ_DP_RDBUFF_R 0x0E
#define REQ_AP_CSW_W    0x01
#define REQ_AP_TAR_W    0x05
#define REQ_AP_DRW_W    0x0D
#define REQ_AP_DRW_R    0x0F

// MEM-AP CSW 配置：32-bit 自增 / 32-bit 不自增 / 8-bit 自增
#define CSW_32BIT_INC   0x23000052U
#define CSW_32BIT_NOINC 0x23000042U
#define CSW_8BIT_INC    0x23000050U

typedef struct __attribute__((packed)) {
    uint32_t algorithm_addr;
    uint32_t break_pointer_addr;
    uint32_t stack_pointer_addr;
    uint32_t static_base_addr;
    uint32_t program_page_addr;
    uint32_t blank_check_addr;
    uint32_t erase_sector_addr;
    uint32_t ram_buffer_addr;
    uint8_t  val_empty;
    uint8_t  reserved[3];
} el_flash_algorithm_info_t;

static struct {
    el_flash_algorithm_info_t flash_info;
    uint32_t pending_addr;
    uint32_t next_algorithm_addr;
    uint32_t program_received;
    uint32_t first_prog_addr;
    uint16_t outstanding_window;
    bool algorithm_loading;
    bool algorithm_loaded;
    bool scope_failed;
    bool is_in_scope;
    // 本地 MEM-AP 状态缓存，避免重复写 DP_SELECT / AP_CSW
    uint32_t cached_select;
    uint32_t cached_csw;
    bool cache_valid;
} s_ctx;

static inline uint16_t read_u16_le(const uint8_t *p)
{
    return (uint16_t)p[0] | ((uint16_t)p[1] << 8);
}

static inline uint32_t read_u32_le(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static bool swd_xfer_ok(uint8_t req, uint32_t *val)
{
    for (int retry = 0; retry < 500; retry++) {
        uint8_t ack = swd_transfer(req, val);
        if (ack == SWD_ACK_OK) {
            return true;
        }
        if (ack != SWD_ACK_WAIT) {
            uint32_t clr = 0x1E;
            swd_transfer(REQ_DP_ABORT_W, &clr);
            return false;
        }
        if (retry > 4) {
            esp_rom_delay_us(20);
        }
    }
    return false;
}

static void ap_cache_reset(void)
{
    s_ctx.cache_valid = false;
}

static bool ap_ensure_bank0_csw(uint32_t csw)
{
    if (!s_ctx.cache_valid || s_ctx.cached_select != 0) {
        uint32_t sel = 0;
        if (!swd_xfer_ok(REQ_DP_SELECT_W, &sel)) return false;
        s_ctx.cached_select = 0;
    }
    if (!s_ctx.cache_valid || s_ctx.cached_csw != csw) {
        uint32_t c = csw;
        if (!swd_xfer_ok(REQ_AP_CSW_W, &c)) return false;
        s_ctx.cached_csw = csw;
    }
    s_ctx.cache_valid = true;
    return true;
}

static bool target_write_u32(uint32_t addr, uint32_t val)
{
    if (!ap_ensure_bank0_csw(CSW_32BIT_INC)) return false;
    if (!swd_xfer_ok(REQ_AP_TAR_W, &addr)) return false;
    if (!swd_xfer_ok(REQ_AP_DRW_W, &val)) return false;
    return swd_xfer_ok(REQ_DP_RDBUFF_R, NULL);
}

static bool target_read_u32(uint32_t addr, uint32_t *out)
{
    if (!ap_ensure_bank0_csw(CSW_32BIT_INC)) return false;
    if (!swd_xfer_ok(REQ_AP_TAR_W, &addr)) return false;
    if (!swd_xfer_ok(REQ_AP_DRW_R, NULL)) return false;
    return swd_xfer_ok(REQ_DP_RDBUFF_R, out);
}

/**
 * @brief 高速写目标板 SRAM（支持任意地址对齐，自动处理 MEM-AP 1KB 边界重设 TAR）
 */
static bool target_write_memory(uint32_t addr, const uint8_t *data, uint32_t size)
{
    // 1. 头部非 4 字节对齐部分按字节写
    while (size > 0 && (addr & 0x03U)) {
        if (!ap_ensure_bank0_csw(CSW_8BIT_INC)) return false;
        uint32_t a = addr;
        uint32_t w = ((uint32_t)(*data)) << ((addr & 3U) * 8U);
        if (!swd_xfer_ok(REQ_AP_TAR_W, &a)) return false;
        if (!swd_xfer_ok(REQ_AP_DRW_W, &w)) return false;
        addr++;
        data++;
        size--;
    }

    // 2. 主体 4 字节对齐高速块写（每次最多不跨越 1KB 边界）
    if (size >= 4) {
        if (!ap_ensure_bank0_csw(CSW_32BIT_INC)) return false;
        while (size >= 4) {
            uint32_t until_1k = 0x400U - (addr & 0x3FFU);
            uint32_t chunk = (size < until_1k) ? (size & ~3U) : (until_1k & ~3U);
            if (chunk == 0) chunk = 4;

            uint32_t a = addr;
            if (!swd_xfer_ok(REQ_AP_TAR_W, &a)) return false;

            for (uint32_t i = 0; i < chunk; i += 4) {
                uint32_t w = read_u32_le(data + i);
                if (!swd_xfer_ok(REQ_AP_DRW_W, &w)) return false;
            }
            addr += chunk;
            data += chunk;
            size -= chunk;
        }
    }

    // 3. 尾部不足 4 字节部分按字节写
    while (size > 0) {
        if (!ap_ensure_bank0_csw(CSW_8BIT_INC)) return false;
        uint32_t a = addr;
        uint32_t w = ((uint32_t)(*data)) << ((addr & 3U) * 8U);
        if (!swd_xfer_ok(REQ_AP_TAR_W, &a)) return false;
        if (!swd_xfer_ok(REQ_AP_DRW_W, &w)) return false;
        addr++;
        data++;
        size--;
    }

    return swd_xfer_ok(REQ_DP_RDBUFF_R, NULL);
}

static bool core_write_reg(uint32_t reg_idx, uint32_t val)
{
    if (!target_write_u32(DCRDR_ADDR, val)) return false;
    if (!target_write_u32(DCRSR_ADDR, reg_idx | (1U << 16))) return false;
    for (int i = 0; i < 100; i++) {
        uint32_t dhcsr = 0;
        if (!target_read_u32(DHCSR_ADDR, &dhcsr)) return false;
        if (dhcsr & S_REGRDY) return true;
    }
    return false;
}

static bool core_read_reg(uint32_t reg_idx, uint32_t *val)
{
    if (!target_write_u32(DCRSR_ADDR, reg_idx)) return false;
    for (int i = 0; i < 100; i++) {
        uint32_t dhcsr = 0;
        if (!target_read_u32(DHCSR_ADDR, &dhcsr)) return false;
        if (dhcsr & S_REGRDY) {
            return target_read_u32(DCRDR_ADDR, val);
        }
    }
    return false;
}

/**
 * @brief 在目标芯片 SRAM 中执行 FlashOS 算法函数并本地轮询等待完成（核心提速引擎！）
 */
static bool flash_syscall_exec(uint32_t pc, uint32_t sb, uint32_t sp, uint32_t lr,
                               uint32_t r0, uint32_t r1, uint32_t r2, uint32_t r3)
{
    // 1. 写入全部参数与上下文寄存器
    if (!core_write_reg(0, r0)) return false;
    if (!core_write_reg(1, r1)) return false;
    if (!core_write_reg(2, r2)) return false;
    if (!core_write_reg(3, r3)) return false;
    if (!core_write_reg(9, sb)) return false;       // R9 = Static Base
    if (!core_write_reg(13, sp)) return false;      // R13 = SP
    if (!core_write_reg(14, lr)) return false;      // R14 = LR (指向 BKPT 断点)
    if (!core_write_reg(15, pc)) return false;      // R15 = PC (函数入口)
    if (!core_write_reg(16, 0x01000000U)) return false; // xPSR = Thumb 模式

    // 2. 启动目标芯片运行 Flash 算法
    if (!target_write_u32(DHCSR_ADDR, DBGKEY | C_DEBUGEN)) return false;

    // 3. 在 C3 本地高速轮询 DHCSR.S_HALT，零 Wi-Fi 往返！（超时 6 秒）
    int64_t t_start = esp_timer_get_time();
    uint32_t poll_cnt = 0;
    while (1) {
        uint32_t dhcsr = 0;
        if (!target_read_u32(DHCSR_ADDR, &dhcsr)) return false;
        if (dhcsr & S_HALT) {
            break;
        }
        if ((esp_timer_get_time() - t_start) > 6000000LL) {
            ESP_LOGE(TAG, "FlashOS 执行超时! PC=0x%08lX", (unsigned long)pc);
            return false;
        }
        poll_cnt++;
        if ((poll_cnt & 0x3FU) == 0) {
            vTaskDelay(1); // 偶尔让出 CPU 喂看门狗，不影响擦写速度
        } else {
            esp_rom_delay_us(50);
        }
    }

    // 4. 读回 R0 检查返回值（FlashOS 规范：0 = 成功）
    uint32_t ret_r0 = 1;
    if (!core_read_reg(0, &ret_r0)) return false;
    return (ret_r0 == 0);
}

static uint32_t make_resp(uint8_t *resp, uint8_t status, uint8_t type)
{
    bool has_echo = (type >= EL_FLASHOS_LOAD_ALGORITHM && type <= EL_OUTSTANDING_CONFIGURE);
    resp[0] = status;
    resp[1] = 0;
    resp[2] = has_echo ? 1 : 0;
    if (has_echo) {
        resp[3] = type;
        return 5;
    }
    return 4;
}

static uint32_t handle_load_algorithm(const uint8_t *req, uint8_t *resp)
{
    uint16_t length = ((uint16_t)req[0] << 8) | req[1];
    req += 2;
    if (length < 8) goto fail;

    uint32_t flags = read_u32_le(req); req += 4;
    uint32_t algo_addr = read_u32_le(req); req += 4;
    length -= 8;

    bool has_desc = (flags & EL_LOAD_ALGORITHM_DESCRIPTION_PRESENT) != 0;
    bool is_last  = (flags & EL_LOAD_ALGORITHM_LAST_DATA) != 0;
    if ((flags & EL_LOAD_ALGORITHM_FLAGS_RESERVED) != 0) goto fail;

    if (has_desc) {
        const size_t desc_off = offsetof(el_flash_algorithm_info_t, break_pointer_addr);
        const size_t desc_len = sizeof(el_flash_algorithm_info_t) - desc_off;
        if (length < desc_len) goto fail;

        s_ctx.flash_info.algorithm_addr = algo_addr;
        memcpy((uint8_t *)&s_ctx.flash_info + desc_off, req, desc_len);
        req += desc_len;
        length -= (uint16_t)desc_len;

        s_ctx.algorithm_loading = true;
        s_ctx.algorithm_loaded = false;
        s_ctx.pending_addr = s_ctx.flash_info.ram_buffer_addr;
        s_ctx.program_received = 0;
    } else if (!s_ctx.algorithm_loading || algo_addr != s_ctx.next_algorithm_addr) {
        goto fail;
    }

    if (length > 0 && !target_write_memory(algo_addr, req, length)) {
        goto fail;
    }

    s_ctx.next_algorithm_addr = algo_addr + length;
    if (is_last) {
        s_ctx.algorithm_loading = false;
        s_ctx.algorithm_loaded = true;
        ESP_LOGI(TAG, "FlashOS 算法加载完成 (RAM buf=0x%08lX)",
                 (unsigned long)s_ctx.flash_info.ram_buffer_addr);
    }
    return make_resp(resp, EL_VENDOR_STATUS_OK, EL_FLASHOS_LOAD_ALGORITHM);

fail:
    s_ctx.algorithm_loading = false;
    s_ctx.algorithm_loaded = false;
    s_ctx.next_algorithm_addr = 0;
    return make_resp(resp, EL_VENDOR_STATUS_FAILED, EL_FLASHOS_LOAD_ALGORITHM);
}

static uint32_t handle_execute_function(const uint8_t *req, uint8_t *resp)
{
    uint16_t length = ((uint16_t)req[0] << 8) | req[1];
    if (!s_ctx.algorithm_loaded || length != 32) {
        return make_resp(resp, EL_VENDOR_STATUS_FAILED, EL_FLASHOS_EXECUTE_FUNCTION);
    }
    req += 2;
    uint32_t r0 = read_u32_le(req); req += 4;
    uint32_t r1 = read_u32_le(req); req += 4;
    uint32_t r2 = read_u32_le(req); req += 4;
    uint32_t r3 = read_u32_le(req); req += 4;
    uint32_t pc = read_u32_le(req); req += 4;
    uint32_t sb = read_u32_le(req); req += 4;
    uint32_t sp = read_u32_le(req); req += 4;
    uint32_t lr = read_u32_le(req);

    ap_cache_reset();
    bool ok = flash_syscall_exec(pc, sb, sp, lr, r0, r1, r2, r3);
    return make_resp(resp, ok ? EL_VENDOR_STATUS_OK : EL_VENDOR_STATUS_FAILED, EL_FLASHOS_EXECUTE_FUNCTION);
}

static uint32_t handle_erase_sector(const uint8_t *req, uint8_t *resp)
{
    uint16_t length = ((uint16_t)req[0] << 8) | req[1];
    if (!s_ctx.algorithm_loaded || length != 8) {
        return make_resp(resp, EL_VENDOR_STATUS_FAILED, EL_FLASHOS_ERASE_SECTOR);
    }
    req += 2;
    uint32_t address = read_u32_le(req); req += 4;
    uint32_t size = read_u32_le(req);

    const el_flash_algorithm_info_t *info = &s_ctx.flash_info;
    if (info->blank_check_addr != 0) {
        if (flash_syscall_exec(info->blank_check_addr, info->static_base_addr,
                               info->stack_pointer_addr, info->break_pointer_addr,
                               address, size, info->val_empty, 0)) {
            return make_resp(resp, EL_VENDOR_STATUS_OK, EL_FLASHOS_ERASE_SECTOR);
        }
    }

    bool ok = flash_syscall_exec(info->erase_sector_addr, info->static_base_addr,
                                 info->stack_pointer_addr, info->break_pointer_addr,
                                 address, 0, 0, 0);
    return make_resp(resp, ok ? EL_VENDOR_STATUS_OK : EL_VENDOR_STATUS_FAILED, EL_FLASHOS_ERASE_SECTOR);
}

static uint32_t handle_program_page(const uint8_t *req, uint8_t *resp)
{
    const el_flash_algorithm_info_t *info = &s_ctx.flash_info;
    if (!s_ctx.algorithm_loaded) goto fail;

    uint16_t length = ((uint16_t)req[0] << 8) | req[1];
    req += 2;
    if (length < 1) goto fail;

    uint8_t indicator = *req++;
    length--;
    if ((indicator & EL_PROGRAM_PAGE_FLAGS_RESERVED) != 0) goto fail;
    bool is_last = (indicator & EL_PROGRAM_PAGE_LAST_DATA) != 0;

    uint32_t addr = 0, flash_size = 0;
    if (is_last) {
        if (length < 8) goto fail;
        addr = read_u32_le(req); req += 4;
        flash_size = read_u32_le(req); req += 4;
        length -= 8;
    }

    uint32_t total = s_ctx.program_received + length;
    if (is_last && total < flash_size) goto fail;

    if (length > 0 && !target_write_memory(s_ctx.pending_addr, req, length)) {
        goto fail;
    }

    if (!is_last) {
        s_ctx.pending_addr += length;
        s_ctx.program_received = total;
        return make_resp(resp, EL_VENDOR_STATUS_OK, EL_FLASHOS_PROGRAM_PAGE);
    }

    if (s_ctx.first_prog_addr == 0) {
        s_ctx.first_prog_addr = addr;
    }
    bool ok = flash_syscall_exec(info->program_page_addr, info->static_base_addr,
                                 info->stack_pointer_addr, info->break_pointer_addr,
                                 addr, flash_size, info->ram_buffer_addr, 0);
    s_ctx.pending_addr = info->ram_buffer_addr;
    s_ctx.program_received = 0;
    return make_resp(resp, ok ? EL_VENDOR_STATUS_OK : EL_VENDOR_STATUS_FAILED, EL_FLASHOS_PROGRAM_PAGE);

fail:
    s_ctx.pending_addr = info->ram_buffer_addr;
    s_ctx.program_received = 0;
    return make_resp(resp, EL_VENDOR_STATUS_FAILED, EL_FLASHOS_PROGRAM_PAGE);
}

/**
 * @brief 进入 FlashOS 前关闭并刷新 Cortex-M7 (如 STM32H7) 的 D-Cache / I-Cache
 *        防止 FlashOS 烧录和 Keil Verify 阶段被 M7 缓存干扰导致写入未落盘或校验读出旧 0xFF
 */
static void cortex_m7_disable_and_flush_caches(void)
{
    uint32_t cpuid = 0;
    if (!target_read_u32(CPUID_ADDR, &cpuid)) return;
    if (((cpuid >> 4) & 0xFFFU) != 0xC27U) {
        return; // 非 Cortex-M7，无需处理
    }

    uint32_t ccr = 0;
    if (!target_read_u32(SCB_CCR_ADDR, &ccr)) return;

    if (ccr & (SCB_CCR_DC_MSK | SCB_CCR_IC_MSK)) {
        // 先关闭 DC / IC，阻止新的缓存分配
        uint32_t new_ccr = ccr & ~(SCB_CCR_DC_MSK | SCB_CCR_IC_MSK);
        target_write_u32(SCB_CCR_ADDR, new_ccr);
    }

    if (ccr & SCB_CCR_DC_MSK) {
        if (target_write_u32(SCB_CSSELR_ADDR, 0)) {
            uint32_t ccsidr = 0;
            if (target_read_u32(SCB_CCSIDR_ADDR, &ccsidr)) {
                uint32_t sets = (ccsidr >> 13) & 0x7FFFU;
                uint32_t ways = (ccsidr >> 3) & 0x3FFU;
                if (sets <= 511U && ways <= 3U) {
                    if (ap_ensure_bank0_csw(CSW_32BIT_NOINC)) {
                        uint32_t tar = SCB_DCCISW_ADDR;
                        if (swd_xfer_ok(REQ_AP_TAR_W, &tar)) {
                            for (uint32_t s = 0; s <= sets; s++) {
                                for (uint32_t w = 0; w <= ways; w++) {
                                    uint32_t val = (w << 30) | (s << 5);
                                    if (!swd_xfer_ok(REQ_AP_DRW_W, &val)) {
                                        goto done_dcache;
                                    }
                                }
                            }
                            swd_xfer_ok(REQ_DP_RDBUFF_R, NULL);
                        }
                    }
done_dcache:
                    ap_ensure_bank0_csw(CSW_32BIT_INC);
                    ESP_LOGI(TAG, "Cortex-M7 D-Cache 已关闭并刷新 (sets=%lu, ways=%lu)",
                             (unsigned long)(sets + 1U), (unsigned long)(ways + 1U));
                }
            }
        }
    }

    if (ccr & SCB_CCR_IC_MSK) {
        target_write_u32(SCB_ICIALLU_ADDR, 0);
    }

    uint32_t mpu_ctrl = 0;
    if (target_read_u32(MPU_CTRL_ADDR, &mpu_ctrl) && (mpu_ctrl & 1U)) {
        target_write_u32(MPU_CTRL_ADDR, 0);
        ESP_LOGI(TAG, "Cortex-M7 MPU 已关闭 (原 CTRL=0x%08lX)", (unsigned long)mpu_ctrl);
    }
}

void el_vendor_reset(void)
{
    memset(&s_ctx, 0, sizeof(s_ctx));
    s_ctx.outstanding_window = 1;
}

bool el_vendor_is_in_scope(void)
{
    return s_ctx.is_in_scope;
}

uint32_t el_vendor_execute(const uint8_t *request, uint8_t *response)
{
    response[0] = EL_VENDOR_COMMAND_PREFIX;
    uint8_t *resp_body = &response[1];
    uint8_t type = request[1];
    const uint8_t *req_body = &request[2]; // 指向 2 字节大端 payload_len

    if (s_ctx.scope_failed && type != EL_VENDOR_SCOPE_EXIT) {
        return make_resp(resp_body, EL_VENDOR_STATUS_FAILED, type);
    }
    if (!s_ctx.is_in_scope && type >= EL_FLASHOS_LOAD_ALGORITHM && type <= EL_OUTSTANDING_CONFIGURE) {
        return make_resp(resp_body, EL_VENDOR_STATUS_FAILED, type);
    }

    uint32_t ret = 0;
    uint16_t plen = ((uint16_t)req_body[0] << 8) | req_body[1];

    switch (type) {
    case EL_CAPABILITY:
        if (plen == 1 && req_body[2] == 0) {
            memcpy(resp_body, k_capability_response, sizeof(k_capability_response));
            ret = sizeof(k_capability_response) + 1U;
        } else {
            ret = make_resp(resp_body, EL_VENDOR_STATUS_FAILED, type);
        }
        break;

    case EL_NATIVE_COMMAND_PASSTHROUGH: {
        uint32_t n = dap_execute_command(req_body + 2, resp_body + 3);
        resp_body[0] = EL_VENDOR_STATUS_OK;
        resp_body[1] = (uint8_t)((n >> 8) & 0xFF);
        resp_body[2] = (uint8_t)(n & 0xFF);
        ret = n + 4;
        break;
    }

    case EL_VENDOR_SCOPE_ENTER:
        if (s_ctx.is_in_scope || plen != 0) {
            ret = make_resp(resp_body, EL_VENDOR_STATUS_FAILED, type);
        } else {
            el_vendor_reset();
            s_ctx.is_in_scope = true;
            ap_cache_reset();
            cortex_m7_disable_and_flush_caches();
            ESP_LOGI(TAG, ">>> 进入 FlashOS 无线高速烧录模式! <<<");
            ret = make_resp(resp_body, EL_VENDOR_STATUS_OK, type);
        }
        break;

    case EL_VENDOR_SCOPE_EXIT:
        if (!s_ctx.is_in_scope || plen != 0) {
            ret = make_resp(resp_body, EL_VENDOR_STATUS_FAILED, type);
        } else {
            if (s_ctx.first_prog_addr != 0) {
                uint32_t first_word = 0;
                if (target_read_u32(s_ctx.first_prog_addr, &first_word)) {
                    ESP_LOGI(TAG, "<<< 退出 FlashOS | 读回首字 [0x%08lX]=0x%08lX >>>",
                             (unsigned long)s_ctx.first_prog_addr, (unsigned long)first_word);
                    if (first_word == 0xFFFFFFFFU) {
                        uint32_t cr1 = 0, sr1 = 0, optsr = 0;
                        target_read_u32(0x5200200CU, &cr1);
                        target_read_u32(0x52002010U, &sr1);
                        target_read_u32(0x5200201CU, &optsr);
                        ESP_LOGW(TAG, "STM32H7 FLASH 诊断: CR1=0x%08lX SR1=0x%08lX OPTSR=0x%08lX",
                                 (unsigned long)cr1, (unsigned long)sr1, (unsigned long)optsr);
                    }
                }
            } else {
                ESP_LOGI(TAG, "<<< 退出 FlashOS 无线高速烧录模式 >>>");
            }
            ret = make_resp(resp_body, EL_VENDOR_STATUS_OK, type);
            el_vendor_reset();
        }
        break;

    case EL_FLASHOS_LOAD_ALGORITHM:
        ret = handle_load_algorithm(req_body, resp_body);
        break;

    case EL_FLASHOS_EXECUTE_FUNCTION:
        ret = handle_execute_function(req_body, resp_body);
        break;

    case EL_FLASHOS_ERASE_SECTOR:
        ret = handle_erase_sector(req_body, resp_body);
        break;

    case EL_FLASHOS_PROGRAM_PAGE:
        ret = handle_program_page(req_body, resp_body);
        break;

    case EL_OUTSTANDING_CONFIGURE:
        if (!s_ctx.is_in_scope || plen != 2) {
            ret = make_resp(resp_body, EL_VENDOR_STATUS_FAILED, type);
        } else {
            uint16_t requested = read_u16_le(req_body + 2);
            uint16_t granted = (requested == 0) ? s_ctx.outstanding_window :
                               (requested > EL_MAX_OUTSTANDING_WINDOW ? EL_MAX_OUTSTANDING_WINDOW : requested);
            if (requested != 0) {
                s_ctx.outstanding_window = granted;
            }
            resp_body[0] = EL_VENDOR_STATUS_OK;
            resp_body[1] = 0;
            resp_body[2] = 5;
            resp_body[3] = EL_OUTSTANDING_CONFIGURE;
            resp_body[4] = (uint8_t)(granted & 0xFF);
            resp_body[5] = (uint8_t)(granted >> 8);
            resp_body[6] = (uint8_t)(EL_MAX_OUTSTANDING_WINDOW & 0xFF);
            resp_body[7] = (uint8_t)(EL_MAX_OUTSTANDING_WINDOW >> 8);
            ret = 9;
        }
        break;

    default:
        ret = make_resp(resp_body, EL_VENDOR_STATUS_FAILED, type);
        break;
    }

    if (s_ctx.is_in_scope && s_ctx.outstanding_window > 1 &&
        type != EL_VENDOR_SCOPE_EXIT && resp_body[0] == EL_VENDOR_STATUS_FAILED) {
        s_ctx.scope_failed = true;
    }

    return ret;
}
