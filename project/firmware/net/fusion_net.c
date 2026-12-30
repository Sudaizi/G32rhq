/* USB2 -> U3 CH397A -> U6 CH182D -> U1 ENET0。USB 枚举由 U3 独立完成。 */
#include "fusion_net.h"
#include "net_frame.h"
#include "board.h"
#include "control.h"
#include "gd32h73x_75x.h"
#include "gd32h73x_75x_enet.h"
#include "gd32h73x_75x_gpio.h"
#include "gd32h73x_75x_rcu.h"
#include "gd32h73x_75x_syscfg.h"
#include <stdio.h>

/* AN111 推荐 ENET DMA 位于 AHB SRAM0。board_init 将该区域配置为不可缓存。
 * DMA 与 CPU 用 DAV 交接，帧和描述符表均按 32 字节边界排布。 */
enum { SLOTS = 4, BUFFER_BYTES = 1536, TX_KICK_MS = 10, TX_RETRY_MS = 50,
       LONG_POLL_GAP_MS = 175 }; /* V1.0 单次请求超时，仅用于统计 */
typedef struct {
    volatile enet_descriptors_struct rx[SLOTS], tx[SLOTS];
    uint8_t input[SLOTS][BUFFER_BYTES], output[SLOTS][BUFFER_BYTES];
} dma_memory_t;

static dma_memory_t dma __attribute__((section(".bss.ARM.__at_0x30000000"), aligned(32)));
static uint8_t rx_index, tx_index;
static uint8_t mac[6];
static uint8_t tx_pending;
static uint32_t tx_progress_ms, last_poll_ms;
static bool tx_retried;

/* F2 NET GET 的复位原因编号。前 24 字节诊断布局保持不变。 */
typedef enum {
    NET_BOOT = 0, NET_RESET_TIMEOUT, NET_MDIO_TIMEOUT, NET_PHY_INVALID,
    NET_LINK_DOWN, NET_BUS_ERROR, NET_TX_STUCK, NET_STATE_ERROR
} reset_reason;

/* 可在调试器中观察，mbps 为零时没有可用链路。 */
volatile struct {
    uint32_t resets, rx_frames, tx_frames, rx_errors;
    uint16_t id1, id2, bmsr;
    uint8_t addr, mbps;
    uint32_t last_reason, last_reset_ms, tx_errors;
    uint32_t phy_transient, link_losses, mdio_errors;
    uint32_t rx_resumes, tx_resumes, tx_stalls, bus_errors;
    uint32_t max_gap_ms, long_gaps, last_gap_ms;
} fusion_net_diag;

/* CH182DS1 V1.7 表 5-1，采用标准 Clause 22 寄存器。 */
enum { ID1_REG = 2, ID2_REG = 3, ADVERTISE_REG = 4, PARTNER_REG = 5 };
typedef enum {
    RESETTING, READ_ID1, READ_ID2, READ_CONTROL, WAIT_LINK,
    READ_STATUS, VERIFY_STATUS, READ_ADVERTISE, READ_PARTNER
} phy_state_t;
static phy_state_t phase;
static uint32_t started_ms, last_control_ms;
static uint16_t advertised;

/* 包到达即唤醒前台。校验和与协议解析可被 USB 抢占。 */
void ENET0_IRQHandler(void)
{
    ENET_DMA_STAT(ENET0) = ENET_DMA_STAT_RS | ENET_DMA_STAT_NI;
    __DSB();
    __SEV();
}

static void rmii_pins(uint32_t gpio, uint32_t pins)
{
    gpio_af_set(gpio, GPIO_AF_11, pins);
    gpio_output_options_set(gpio, GPIO_OTYPE_PP, GPIO_OSPEED_100_220MHZ, pins);
    gpio_mode_set(gpio, GPIO_MODE_AF, GPIO_PUPD_NONE, pins);
}

static void reset_mac(uint32_t now, reset_reason reason)
{
    if (fusion_net_diag.mbps) control_link_down();
    fusion_net_diag.mbps = 0;
    ++fusion_net_diag.resets;
    fusion_net_diag.last_reason = reason;
    fusion_net_diag.last_reset_ms = now;
    if (reason == NET_LINK_DOWN) ++fusion_net_diag.link_losses;
    if (reason == NET_MDIO_TIMEOUT || reason == NET_PHY_INVALID) ++fusion_net_diag.mdio_errors;
    if (reason == NET_TX_STUCK) ++fusion_net_diag.tx_stalls;
    if (reason == NET_BUS_ERROR) ++fusion_net_diag.bus_errors;
    tx_pending = 0;
    tx_retried = false;
    enet_deinit(ENET0);
    ENET_DMA_BCTL(ENET0) |= ENET_DMA_BCTL_SWR;
    started_ms = now;
    phase = RESETTING;
}

void fusion_net_init(void)
{
    /* UID 生成稳定的本地单播 MAC，避免多块板使用同一个地址。 */
    uint32_t uid[3], hash = 2166136261u;
    board_uid(uid);
    for (size_t i = 0; i < sizeof(uid); ++i) {
        hash = (hash ^ ((const uint8_t *)uid)[i]) * 16777619u;
    }
    mac[0] = 0x02;
    mac[1] = 0x75;
    for (unsigned i = 0; i < 4; ++i) {
        mac[2 + i] = (uint8_t)(hash >> (8 * i));
    }

    rcu_periph_clock_enable(RCU_GPIOA);
    rcu_periph_clock_enable(RCU_GPIOB);
    rcu_periph_clock_enable(RCU_GPIOC);
    rcu_periph_clock_enable(RCU_SYSCFG);
    syscfg_enet_phy_interface_config(ENET0, SYSCFG_ENET_PHY_RMII);
    /* U6.7 输出 50MHz 到 PA1。PC4 为 U6 的 CLKCTL 绑定位，不得上拉。 */
    rmii_pins(GPIOA, GPIO_PIN_1  | GPIO_PIN_2  | GPIO_PIN_7);  /* REF_CLK, MDIO, CRS_DV */
    rmii_pins(GPIOB, GPIO_PIN_11 | GPIO_PIN_12 | GPIO_PIN_13); /* TX_EN, TXD0, TXD1 */
    rmii_pins(GPIOC, GPIO_PIN_1  | GPIO_PIN_4  | GPIO_PIN_5);  /* MDC, RXD0, RXD1 */
    rcu_periph_clock_enable(RCU_ENET0);
    rcu_periph_clock_enable(RCU_ENET0TX);
    rcu_periph_clock_enable(RCU_ENET0RX);
    NVIC_SetPriority(ENET0_IRQn, 5);
    NVIC_ClearPendingIRQ(ENET0_IRQn);
    NVIC_EnableIRQ(ENET0_IRQn);
    fusion_net_diag.addr = 1;
    reset_mac(board_millis(), NET_BOOT);
}

static void start_dma(uint16_t common)
{
    /* 按链路双方通告的最高共同模式配置 MAC。 */
    enet_mediamode_enum mode;
    if (common & 0x100u)      mode = ENET_100M_FULLDUPLEX;
    else if (common & 0x80u)  mode = ENET_100M_HALFDUPLEX;
    else if (common & 0x40u)  mode = ENET_10M_FULLDUPLEX;
    else if (common & 0x20u)  mode = ENET_10M_HALFDUPLEX;
    else return;
    if (enet_init(ENET0, mode, ENET_NO_AUTOCHECKSUM, ENET_BROADCAST_FRAMES_PASS) != SUCCESS) {
        return;
    }
    enet_mac_address_set(ENET0, ENET_MAC_ADDRESS0, mac);
    rx_index = tx_index = 0;
    for (unsigned i = 0; i < SLOTS; ++i) {
        unsigned next = (i + 1) % SLOTS;
        dma.rx[i].control_buffer_size = ENET_RDES1_RCHM | BUFFER_BYTES;
        dma.rx[i].buffer1_addr = (uint32_t)dma.input[i];
        dma.rx[i].buffer2_next_desc_addr = (uint32_t)&dma.rx[next];
        dma.rx[i].status = ENET_RDES0_DAV;
        dma.tx[i].control_buffer_size = 0;
        dma.tx[i].buffer1_addr = (uint32_t)dma.output[i];
        dma.tx[i].buffer2_next_desc_addr = (uint32_t)&dma.tx[next];
        dma.tx[i].status = ENET_TDES0_TCHM;
    }
    __DMB();
    ENET_DMA_RDTADDR(ENET0) = (uint32_t)dma.rx;
    ENET_DMA_TDTADDR(ENET0) = (uint32_t)dma.tx;
    ENET_DMA_INTEN(ENET0) = ENET_DMA_INTEN_RIE | ENET_DMA_INTEN_NIE;
    enet_tx_enable(ENET0);
    enet_rx_enable(ENET0);
    fusion_net_diag.mbps = (mode & ENET_MAC_CFG_SPD) ? 100 : 10;
}

/* 不在主循环中等待 MDIO 完成。HCLK 最大 300 MHz，MDC 最大 2.42 MHz。 */
static void mdio(uint32_t reg, uint32_t op, phy_state_t next, uint32_t now)
{
    ENET_MAC_PHY_CTL(ENET0) = ENET_MDC_HCLK_DIV124 | MAC_PHY_CTL_PA(fusion_net_diag.addr) |
                              MAC_PHY_CTL_PR(reg) | op | ENET_MAC_PHY_CTL_PB;
    phase = next;
    started_ms = now;
}

static void poll_phy(uint32_t now)
{
    uint32_t elapsed = now - started_ms;
    if (phase == RESETTING) {
        /* 缺少外部 REF_CLK 时 SWR 不清零，定期重试，不影响 USB。 */
        if (!(ENET_DMA_BCTL(ENET0) & ENET_DMA_BCTL_SWR)) {
            mdio(ID1_REG, ENET_PHY_READ, READ_ID1, now);
        } else if (elapsed >= 250) {
            reset_mac(now, NET_RESET_TIMEOUT);
        }
        return;
    }
    if (ENET_MAC_PHY_CTL(ENET0) & ENET_MAC_PHY_CTL_PB) {
        if (elapsed >= 10) {
            reset_mac(now, NET_MDIO_TIMEOUT);
        }
        return;
    }
    uint16_t value = (uint16_t)ENET_MAC_PHY_DATA(ENET0);
    switch (phase) {
    case READ_ID1:
        fusion_net_diag.id1 = value;
        if (value == 0x7371u) {
            mdio(ID2_REG, ENET_PHY_READ, READ_ID2, now);
        } else if (elapsed >= 50) {
            /* LED0/1 在上电时决定地址低两位。 */
            fusion_net_diag.addr = (fusion_net_diag.addr + 1) & 3u;
            mdio(ID1_REG, ENET_PHY_READ, READ_ID1, now);
        }
        break;
    case READ_ID2:
        fusion_net_diag.id2 = value;
        mdio(PHY_REG_BCR, ENET_PHY_READ, READ_CONTROL, now);
        break;
    case READ_CONTROL:
        last_control_ms = now;
        if (value == 0xffffu || (value & PHY_RESET)) {
            reset_mac(now, NET_PHY_INVALID);
        } else if (!(value & PHY_AUTONEGOTIATION) ||
                   (value & (PHY_POWERDOWN | PHY_ISOLATE | PHY_LOOPBACK))) {
            ENET_MAC_PHY_DATA(ENET0) = PHY_AUTONEGOTIATION | PHY_RESTART_AUTONEGOTIATION;
            mdio(PHY_REG_BCR, ENET_PHY_WRITE, WAIT_LINK, now);
        } else {
            mdio(PHY_REG_BSR, ENET_PHY_READ, READ_STATUS, now);
        }
        break;
    case WAIT_LINK:
        if (elapsed >= 100) {
            /* 未建链时偶尔复查控制位，避免 PHY 复位或进入隔离后一直只读状态。 */
            if (!fusion_net_diag.mbps && now - last_control_ms >= 1000u)
                mdio(PHY_REG_BCR, ENET_PHY_READ, READ_CONTROL, now);
            else mdio(PHY_REG_BSR, ENET_PHY_READ, READ_STATUS, now);
        }
        break;
    case READ_STATUS:
    case VERIFY_STATUS: {
        const uint16_t ready = PHY_LINKED_STATUS | PHY_AUTONEGO_COMPLETE;
        bool invalid = value == 0xffffu || value == 0;
        bool up = !invalid && (value & ready) == ready;
        /* 单次 MDIO 异常或瞬时低值先立即复读，不等待下一个 100 ms 周期。 */
        if (invalid || (fusion_net_diag.mbps && !up)) {
            if (phase == READ_STATUS) mdio(PHY_REG_BSR, ENET_PHY_READ, VERIFY_STATUS, now);
            else {
                fusion_net_diag.bmsr = value;
                reset_mac(now, invalid ? NET_PHY_INVALID : NET_LINK_DOWN);
            }
            break;
        }
        if (phase == VERIFY_STATUS) ++fusion_net_diag.phy_transient;
        fusion_net_diag.bmsr = value;
        if (!fusion_net_diag.mbps && up) {
            mdio(ADVERTISE_REG, ENET_PHY_READ, READ_ADVERTISE, now);
        } else {
            phase = WAIT_LINK;
        }
        break;
    }
    case READ_ADVERTISE:
        advertised = value;
        mdio(PARTNER_REG, ENET_PHY_READ, READ_PARTNER, now);
        break;
    case READ_PARTNER:
        if (value != 0xffffu && advertised != 0xffffu) {
            start_dma(advertised & value);
        }
        phase = WAIT_LINK;
        break;
    default:
        reset_mac(now, NET_STATE_ERROR);
        break;
    }
}

static void resume_rx(void)
{
    /* RBU 也可能在交还最后一个描述符后才置位，空环时同样需要唤醒 DMA。 */
    uint32_t status = ENET_DMA_STAT(ENET0);
    uint32_t flags = status & (ENET_DMA_STAT_RBU | ENET_DMA_STAT_RPS);
    if (!flags && (status & ENET_DMA_STAT_RP) != ENET_RX_STATE_SUSPENDED) return;
    if (flags) ENET_DMA_STAT(ENET0) = flags;
    if (flags & ENET_DMA_STAT_RPS) ENET_DMA_CTL(ENET0) |= ENET_DMA_CTL_SRE;
    __DMB();
    ENET_DMA_RPEN(ENET0) = 0;
    ++fusion_net_diag.rx_resumes;
}

static void resume_tx(void)
{
    ENET_DMA_STAT(ENET0) = ENET_DMA_STAT_TBU | ENET_DMA_STAT_TU | ENET_DMA_STAT_TPS;
    __DMB();
    ENET_DMA_TPEN(ENET0) = 0;
}

/* 只监视真正交给 DMA 的发送任务。正常无报文、TBU 空队列都不会超时。 */
static bool poll_tx(uint32_t now)
{
    while (tx_pending) {
        unsigned head = (tx_index + SLOTS - tx_pending) % SLOTS;
        uint32_t status = dma.tx[head].status;
        if (status & ENET_TDES0_DAV) break;
        if (status & ENET_TDES0_ES) ++fusion_net_diag.tx_errors;
        --tx_pending;
        tx_progress_ms = now;
        tx_retried = false;
    }
    if (!tx_pending) return true;
    uint32_t age = now - tx_progress_ms;
    if (!tx_retried && age >= TX_KICK_MS) {
        ENET_DMA_CTL(ENET0) |= ENET_DMA_CTL_STE;
        resume_tx();
        ++fusion_net_diag.tx_resumes;
        tx_progress_ms = now;
        tx_retried = true;
    } else if (tx_retried && age >= TX_RETRY_MS) {
        reset_mac(now, NET_TX_STUCK);
        return false;
    }
    return true;
}

void fusion_net_poll(void)
{
    /* USB 控制等待也会轮询网口。返回主循环后不得使用进入 USB 之前的旧时间。 */
    uint32_t now_ms = board_millis();
    if (fusion_net_diag.mbps) {
        uint32_t gap = now_ms - last_poll_ms;
        if (gap > fusion_net_diag.max_gap_ms) fusion_net_diag.max_gap_ms = gap;
        if (gap >= LONG_POLL_GAP_MS) {
            ++fusion_net_diag.long_gaps;
            fusion_net_diag.last_gap_ms = now_ms;
        }
    }
    last_poll_ms = now_ms;
    poll_phy(now_ms);
    if (!fusion_net_diag.mbps) {
        return;
    }
    if (ENET_DMA_STAT(ENET0) & ENET_DMA_STAT_FBE) {
        reset_mac(now_ms, NET_BUS_ERROR);
        return;
    }
    if (!poll_tx(now_ms)) return;
    /* 每次至多处理一帧，避免连续网络流量占用 USB 轮询时间。 */
    uint32_t status = dma.rx[rx_index].status;
    if (status & ENET_RDES0_DAV) {
        resume_rx();
        return;
    }
    if (tx_pending == SLOTS) return;
    /* 正常队列中下一空槽必须归 CPU，绝不能覆盖 DMA 仍在读取的缓冲。 */
    if (dma.tx[tx_index].status & ENET_TDES0_DAV) {
        reset_mac(now_ms, NET_STATE_ERROR);
        return;
    }
    __DMB();
    const uint32_t complete = ENET_RDES0_FDES | ENET_RDES0_LDES;
    size_t size = GET_RDES0_FRML(status);
    size_t reply = 0;
    if ((status & (complete | ENET_RDES0_ERRS)) == complete &&
        size >= 4 && size <= NET_FRAME_MAX + 4) {
        ++fusion_net_diag.rx_frames;
        reply = net_frame_reply(dma.input[rx_index], size - 4, dma.output[tx_index],
                                mac, now_ms);
    } else {
        ++fusion_net_diag.rx_errors;
    }
    __DMB();
    dma.rx[rx_index].status = ENET_RDES0_DAV;
    rx_index = (rx_index + 1) % SLOTS;
    __DMB();
    if (!(dma.rx[rx_index].status & ENET_RDES0_DAV)) __SEV();
    resume_rx();
    if (reply) {
        dma.tx[tx_index].control_buffer_size = (uint32_t)reply;
        __DMB();
        dma.tx[tx_index].status = ENET_TDES0_TCHM | ENET_TDES0_FSG |
                                  ENET_TDES0_LSG | ENET_TDES0_DAV;
        tx_index = (tx_index + 1) % SLOTS;
        __DMB();
        if (!tx_pending) tx_progress_ms = board_millis();
        ++tx_pending;
        resume_tx();
        ++fusion_net_diag.tx_frames;
    }
}

size_t fusion_net_report(uint32_t seq, uint8_t *dst, size_t cap)
{
    if (!dst || !cap) return 0;
    /* 诊断字段只在前台更新。NET GET 不消耗业务序号，不会续期。 */
    int n = snprintf((char *)dst, cap,
        "F2 %lu NET %lu %u %lu %lu %lu %lu %lu %lu %lu %lu %lu %lu %lu %lu %lu %lu"
        " %lu %lu %lu",
        (unsigned long)seq, (unsigned long)board_millis(), (unsigned)fusion_net_diag.mbps,
        (unsigned long)fusion_net_diag.resets, (unsigned long)fusion_net_diag.last_reason,
        (unsigned long)fusion_net_diag.last_reset_ms, (unsigned long)fusion_net_diag.rx_frames,
        (unsigned long)fusion_net_diag.tx_frames, (unsigned long)fusion_net_diag.rx_errors,
        (unsigned long)fusion_net_diag.tx_errors, (unsigned long)fusion_net_diag.phy_transient,
        (unsigned long)fusion_net_diag.link_losses, (unsigned long)fusion_net_diag.mdio_errors,
        (unsigned long)fusion_net_diag.rx_resumes, (unsigned long)fusion_net_diag.tx_resumes,
        (unsigned long)fusion_net_diag.tx_stalls, (unsigned long)fusion_net_diag.bus_errors,
        (unsigned long)fusion_net_diag.max_gap_ms, (unsigned long)fusion_net_diag.long_gaps,
        (unsigned long)fusion_net_diag.last_gap_ms);
    return n > 0 && (size_t)n < cap ? (size_t)n : 0;
}
