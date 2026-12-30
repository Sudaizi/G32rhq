#include "bridge.h"
#include "board.h"
#include "control.h"
#include "fusion_net.h"
#include "mouse_report.h"
#include "drv_usb_hw.h"

bridge_state bridge;
volatile usb_stats fusion_usb_diag;
static bool ready;
static bool retry;
static uint32_t retry_at;

void usb_udelay(uint32_t us)
{
    uint32_t start = DWT->CYCCNT;
    uint32_t cycles = (SystemCoreClock / 1000000u) * us;
    while (DWT->CYCCNT - start < cycles) {}
}

void usb_mdelay(uint32_t ms)
{
    /* USB1 首次初始化早于网口。短唤醒脉冲和中断内的时序保持原样。
     * 枚举与雷蛇 Feature 重试在前台运行，等待期间每毫秒也处理一个网络帧。 */
    if (!ready || ms < 10u || __get_IPSR()) {
        board_delay_ms(ms);
        return;
    }
    uint32_t start = board_millis();
    do {
        board_delay_ms(1);
        fusion_net_poll();
    } while (board_millis() - start < ms);
}
void usb_vbus_drive(uint8_t state) { (void)state; } /* USB1.1 直接接 VCC_5V0。 */

static bool phy_clocks(void)
{
    rcu_periph_clock_enable(RCU_PMU);
    /* AN117 §2.4，E15 和 F13 均外供 3.3 V。 */
    pmu_usb_regulator_disable();
    pmu_usb_voltage_detector_enable();
    uint32_t start = board_millis();
    while (!pmu_flag_get(PMU_FLAG_USB33RF))
        if (board_millis() - start > 100) return false;

    rcu_periph_clock_enable(RCU_USBHS0);
    rcu_periph_clock_enable(RCU_USBHS1);
    /*
     * The embedded PHY must be selected and powered before PLLUSBHS is
     * enabled. usb_core_init() repeats these settings after the PLL starts,
     * which is too late for the H759 lock detector.
     */
    ((usb_gr *)USBHS0)->GCCFG |= GCCFG_PWRON;
    __DSB();
    ((usb_gr *)USBHS0)->GUSBCS |= GUSBCS_EMBPHY_HS;
    __DSB();
    ((usb_gr *)USBHS1)->GCCFG |= GCCFG_PWRON;
    __DSB();
    ((usb_gr *)USBHS1)->GUSBCS |= GUSBCS_EMBPHY_HS;
    __DSB();
    /* X1 = 24 MHz，两个 PHY 各自使用 24 / 4 * 80 MHz，兼容 FS。 */
    rcu_pllusb0_config(RCU_PLLUSBHSPRE_HXTAL, RCU_PLLUSBHSPRE_DIV4, RCU_PLLUSBHS_MUL80, RCU_USBHS_DIV10);
    rcu_pllusb1_config(RCU_PLLUSBHSPRE_HXTAL, RCU_PLLUSBHSPRE_DIV4, RCU_PLLUSBHS_MUL80, RCU_USBHS_DIV10);
    RCU_ADDCTL1 |= RCU_ADDCTL1_PLLUSBHS0EN | RCU_ADDCTL1_PLLUSBHS1EN;
    uint32_t stable = RCU_ADDCTL1_PLLUSBHS0STB | RCU_ADDCTL1_PLLUSBHS1STB;
    while ((RCU_ADDCTL1 & stable) != stable)
        if (board_millis() - start > 250) return false;
    rcu_usb48m_clock_config(IDX_USBHS0, RCU_USB48MSRC_PLLUSBHS);
    rcu_usb48m_clock_config(IDX_USBHS1, RCU_USB48MSRC_PLLUSBHS);
    return true;
}

usb_status bridge_core(usb_core_driver *core, uint32_t port, uint32_t speed)
{
    bool host = port == USBHS0;
    usb_para_init(core, port, speed);
    usb_basic_init(&core->bp, &core->regs);
    usb_globalint_disable(&core->regs);
    if (usb_core_init(core->bp, &core->regs) != USB_OK) return USB_FAIL;
    /* 固定分工，不占用 ENET0 的 PB12 和 PB13。 */
    if (host) core->regs.gr->GOTGCS &= ~(GOTGCS_BVOE | GOTGCS_BVOV);
    else core->regs.gr->GOTGCS &= ~(GOTGCS_AVOE | GOTGCS_AVOV);
    usb_curmode_set(&core->regs, host ? HOST_MODE : DEVICE_MODE);
    usb_mdelay(50);
    return USB_OK;
}

void bridge_init(void)
{
    /* 两个中断同优先级，端点缓冲区的所有权在中断内交接。 */
    NVIC_SetPriority(USBHS0_IRQn, 1);
    NVIC_SetPriority(USBHS1_IRQn, 1);
    ready = phy_clocks() && host_start();
    retry = !ready;
    if (retry) {
        ++fusion_usb_diag.errors;
        retry_at = board_millis() + 1000;
    }
}

void bridge_poll(uint32_t now)
{
    if (ready) {
        host_poll(now);
        if (bridge.online) device_poll();
    } else if (retry && (int32_t)(now - retry_at) >= 0) bridge_init();
    uint32_t saved = __get_PRIMASK();
    __disable_irq();
    control_tick(board_millis());
    __set_PRIMASK(saved);

    /*
     * The first AXI SRAM window is configured non-cacheable because it also
     * contains the USBHS DMA state.  Keep this clean operation for probes
     * attached to older builds where the diagnostic object was cacheable.
     */
    SCB_CleanDCache_by_Addr((volatile void *)((uintptr_t)&fusion_usb_diag & ~31u),
                            (int32_t)(((uintptr_t)&fusion_usb_diag & 31u) + sizeof fusion_usb_diag));
}

/*
 * 处理 USB5 恢复后的按键同步及连点取消后的抬起，不负责 USB1 主机轮询。
 * USB1 的轮询必须由 USBHS0 中断独立驱动，避免 USB5 的 IRQ 反向改变
 * 鼠标原始端点的帧节奏。
 */
void bridge_service(void)
{
    if (!bridge.configured || !bridge.online) return;
    if (!bridge.suspended && bridge.mouse_ep) {
        endpoint *e = &bridge.in[bridge.mouse_ep];
        if (!e->busy && !e->pending && !e->halted) {
            uint8_t generated[REPORT_MAX];
            size_t n = mouse_resume(generated, e->mps);
            if (n) device_send(bridge.mouse_ep, generated, (uint8_t)n);
        }
    }
}

bool bridge_send_idle(uint8_t ep)
{
    if (!bridge.configured || !bridge.online || bridge.suspended || ep != bridge.mouse_ep)
        return false;
    endpoint *e = &bridge.in[ep];
    if (!e->mps || e->busy || e->pending || e->running || e->halted) return false;

    uint8_t generated[REPORT_MAX];
    size_t n = mouse_resume(generated, e->mps);
    bool injected = false;
    if (!n) {
        n = mouse_idle(generated, e->mps, board_millis());
        injected = n != 0;
    }
    if (!n) return false;
    device_send(ep, generated, (uint8_t)n);
    if (injected) ++fusion_usb_diag.injected;
    return true;
}
