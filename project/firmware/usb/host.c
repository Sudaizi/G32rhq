#include "bridge.h"
#include "board.h"
#include "control.h"
#include "drv_usb_hw.h"
#include "drv_usbh_int.h"
#include "fusion_net.h"
#include "mouse_report.h"
#include <string.h>

/* USB1 (USBHS0)。通道 0/1 用于 EP0 OUT/IN，2..8 为 IN，9..15 为 OUT。 */
static usb_core_driver h;
static usbh_host context;
static uint32_t speed, next_try;
static uint32_t frame;
static uint16_t last_frame;
static volatile bool removed;
static volatile uint32_t mouse_started;
static uint8_t hyperpolling_retry;
static bool waiting;
static uint8_t report[CTRL_MAX] __attribute__((aligned(4)));

#define RAZER_VID                  0x1532u
#define RAZER_HYPERPOLLING_PID     0x00B3u
#define RAZER_HYPERPOLLING_WAIT_MS 60u

static bool is_razer_hyperpolling(void)
{
    return fusion_usb_diag.vid == RAZER_VID &&
           fusion_usb_diag.pid == RAZER_HYPERPOLLING_PID;
}

static bool is_razer_feature_set(const usb_req *req)
{
    return req && is_razer_hyperpolling() && req->bmRequestType == 0x21u &&
           req->bRequest == 9u && (req->wValue >> 8) == 3u &&
           req->wIndex == 0u;
}

static uint8_t noop(usbh_host *ctx) { (void)ctx; return 0; }
static uint8_t unplug(usbh_host *ctx)
{
    (void)ctx;
    removed = true;
    bridge.configured = false;
    return 0;
}
static usbh_ev_cb callbacks = {noop, unplug, noop, noop, noop};
usbh_ev_cb *usbh_int_fop = &callbacks;

void USBHS0_IRQHandler(void)
{
    usbh_isr(&h);
    if (bridge.configured && bridge.online) host_service();
    bridge_service();
}

bool host_start(void)
{
    h.host.data = &context;
    if (bridge_core(&h, USBHS0, USB_SPEED_HIGH) != USB_OK || usb_host_init(&h) != USB_OK) return false;
    NVIC_ClearPendingIRQ(USBHS0_IRQn);
    NVIC_EnableIRQ(USBHS0_IRQn);
    usb_globalint_enable(&h.regs);
    return true;
}

static void open_pipe(uint8_t ch, uint8_t addr, uint8_t ep, uint8_t dir, uint8_t mps)
{
    usb_pipe *p = &h.host.pipe[ch];
    *p = (usb_pipe){
        .in_used = 1, .dev_addr = addr, .dev_speed = speed,
        .ep = {ep, dir, ep ? USB_EPTYPE_INTR : USB_EPTYPE_CTRL, mps}
    };
    usb_pipe_init(&h, ch);
    /* HCHCTL.MPC=01，每个微帧一个事务。 */
    if (ep) h.regs.pr[ch]->HCHCTL |= BIT(20);
}

static void submit(uint8_t ch, uint32_t pid, uint8_t *data, uint16_t len)
{
    usb_pipe *p = &h.host.pipe[ch];
    p->DPID = pid;
    p->xfer_buf = data;
    p->xfer_len = len;
    p->xfer_count = 0;
    h.host.backup_xfercount[ch] = 0;
    p->urb_state = URB_IDLE;
    p->pp_status = PIPE_IDLE;
    usb_pipe_xfer(&h, ch);
}

/* 枚举和厂商请求在前台逐包提交，等待期间 USB 中断仍可转发鼠标。 */
static int packet(uint8_t ch, uint32_t pid, uint8_t *data, uint16_t n)
{
    usb_pipe *p = &h.host.pipe[ch];
    uint32_t start = board_millis();
    do {
        submit(ch, pid, data, n);
        while (p->urb_state == URB_IDLE) {
            /* 厂商控制读写可能反复 NAK。等待时仍在前台逐帧处理 USB2，
             * 防止实时位移和 STOP 堵在 DMA 接收环中。 */
            fusion_net_poll();
            if (removed || board_millis() - start >= 150u) {
                NVIC_DisableIRQ(USBHS0_IRQn);
                h.regs.pr[ch]->HCHINTEN = 0;
                p->xfer_buf = NULL;
                usb_pipe_halt(&h, ch);
                NVIC_EnableIRQ(USBHS0_IRQn);
                /* 超时后重枚举，不能让上一笔控制传输的中断配对到下一请求。 */
                removed = true;
                return -1;
            }
            __disable_irq();
            if (p->urb_state == URB_IDLE) __WFI();
            __enable_irq();
        }
        if (p->urb_state == URB_DONE) return ch ? (int)h.host.backup_xfercount[ch] : n;
        if (p->urb_state != URB_NOTREADY) return -1;
    } while (!removed && board_millis() - start < 150u);
    return -1;
}

int host_control(usb_req req, uint8_t *data)
{
    static uint8_t scratch[64] __attribute__((aligned(4)));
    if (req.wLength > CTRL_MAX || (req.wLength && !data) || removed) return -1;
    memcpy(scratch, &req, 8);
    context.control.ctl_state = CTL_DATA;
    if (packet(0, PIPE_DPID_SETUP, scratch, 8) != 8) return -1;
    bool in = (req.bmRequestType & 0x80u) != 0;
    unsigned done = 0, mps = h.host.pipe[0].ep.mps;
    uint32_t pid = PIPE_DPID_DATA1;
    while (done < req.wLength) {
        unsigned n = USB_MIN(mps, req.wLength - done);
        if (!in) memcpy(scratch, data + done, n);
        int actual = packet(in, pid, scratch, (uint16_t)n);
        if (actual < 0 || (unsigned)actual > n) return -1;
        if (in) memcpy(data + done, scratch, (unsigned)actual);
        done += (unsigned)actual;
        if ((unsigned)actual < mps) break;
        pid = pid == PIPE_DPID_DATA1 ? PIPE_DPID_DATA0 : PIPE_DPID_DATA1;
    }
    bool out_status = in && req.wLength;
    if (out_status) context.control.ctl_state = CTL_STATUS_OUT;
    if (packet(!out_status, PIPE_DPID_DATA1, scratch, 0) != 0) return -1;
    /*
     * HyperPolling uses a feature report on interface 0 as a command and
     * needs time to prepare the matching GET_REPORT response.  Razer's
     * driver waits about 59.9 ms for PID 00B3.  Without this gap, Synapse
     * sees the dongle but cannot discover the paired Viper mouse through
     * the proxy.
     */
    if (is_razer_feature_set(&req)) usb_mdelay(RAZER_HYPERPOLLING_WAIT_MS);
    return (int)done;
}

static uint16_t le16(const uint8_t *p) { return (uint16_t)(p[0] | (p[1] << 8)); }

static bool parse_config(void)
{
    unsigned iface = INTERFACES;
    bool hid = false;
    for (unsigned i = 0; i < bridge.length; ) {
        uint8_t *p = bridge.config + i;
        unsigned n = p[0];
        if (n < 2 || n > bridge.length - i) return false;
        if (p[1] == 4) {
            if (n < 9 || p[2] >= INTERFACES || p[3]) return false;
            iface = p[2];
            hid = p[5] == USB_CLASS_HID;
        } else if (p[1] == 0x21 && hid && n >= 9 && p[6] == 0x22) {
            bridge.report_len[iface] = le16(p + 7);
        } else if (p[1] == 5) {
            if (n < 7 || iface >= INTERFACES || (p[3] & 3u) != 3) return false;
            unsigned ep = p[2] & 0x7fu;
            unsigned max = le16(p + 4);
            if (!ep || ep >= ENDPOINTS || !max || max > REPORT_MAX || !p[6]) return false;
            endpoint *e = (p[2] & 128u) ? &bridge.in[ep] : &bridge.out[ep];
            if (e->mps) return false;
            e->mps = max;
            e->iface = iface;
            e->interval = p[6];
        }
        i += n;
    }
    return true;
}

static void open_control(uint8_t addr, uint8_t mps)
{
    open_pipe(0, addr, 0, 0, mps);
    open_pipe(1, addr, 0, 1, mps);
}

static bool enumerate(void)
{
    uint8_t *dev = bridge.device, *cfg = bridge.config;
    usb_port_reset(&h);
    if (removed || !(*h.regs.HPCS & HPCS_PE)) return false;
    speed = usb_curspeed_get(&h);
    fusion_usb_diag.usb1_mbps = speed == PORT_SPEED_HIGH ? 480u : speed == PORT_SPEED_FULL ? 12u : 1u;
    open_control(0, speed == PORT_SPEED_HIGH ? 64 : 8);
    if (host_control((usb_req){0x80, 6, 0x100, 0, 8}, dev) != 8) return false;
    if (dev[7] != 8 && dev[7] != 16 && dev[7] != 32 && dev[7] != 64) return false;
    open_control(0, dev[7]);
    if (host_control((usb_req){0, 5, 1, 0, 0}, NULL) < 0) return false;
    board_delay_ms(3);
    open_control(1, dev[7]);
    if (host_control((usb_req){0x80, 6, 0x100, 0, 18}, dev) != 18 ||
        dev[0] != 18 || dev[1] != 1 || dev[17] != 1) return false;
    fusion_usb_diag.vid = le16(dev + 8);
    fusion_usb_diag.pid = le16(dev + 10);
    if (host_control((usb_req){0x80, 6, 0x200, 0, 9}, cfg) != 9 ||
        cfg[0] != 9 || cfg[1] != 2 || !cfg[5]) return false;
    bridge.length = le16(cfg + 2);
    if (bridge.length < 9 || bridge.length > CTRL_MAX ||
        host_control((usb_req){0x80, 6, 0x200, 0, bridge.length}, cfg) != bridge.length ||
        !parse_config()) return false;
    if (host_control((usb_req){0, 9, cfg[5], 0, 0}, NULL) < 0) return false;
    for (unsigned ep = 1; ep < ENDPOINTS; ++ep) {
        endpoint *e = &bridge.in[ep];
        uint16_t n = bridge.report_len[e->iface];
        if (!e->mps || !n || n > CTRL_MAX) continue;
        /* Some Razer 00B3 firmware advertises a 94-byte report descriptor
         * but ends the control transfer at 85 bytes.  Windows accepts this
         * short HID descriptor and parses the bytes that were received.  A
         * strict equality check leaves the dongle online with mouse_ep == 0,
         * so only the receiver appears on the PC. */
        int got = host_control((usb_req){0x81, 6, 0x2200, e->iface, n}, report);
        if (got > 0 && got <= n && mouse_parse(report, (size_t)got)) {
            bridge.mouse_ep = ep;
            break;
        }
    }
    /*
     * The HyperPolling dongle can occasionally complete the device and
     * configuration descriptors while its HID report descriptor is not
     * ready yet.  Do not mark that receiver online with mouse_ep == 0.
     * Retry a few times so a transient report-descriptor failure cannot
     * leave the board permanently in the "dongle present, mouse absent"
     * state.  Unknown HID layouts keep the existing raw-forwarding path.
     */
    if (!removed && !bridge.mouse_ep && is_razer_hyperpolling() &&
        hyperpolling_retry < 3u) {
        ++hyperpolling_retry;
        return false;
    }
    hyperpolling_retry = 0;
    /* A Razer receiver without a parsed mouse endpoint is not a usable
     * enumeration. Do not set bridge.online in this state. The old code
     * returned success after three attempts, which permanently exposed only
     * the receiver to Synapse until a USB reset or power cycle. */
    if (is_razer_hyperpolling() && !bridge.mouse_ep) return false;
    return !removed;
}

void host_poll(uint32_t now)
{
    uint32_t port = *h.regs.HPCS;
    bool lost = bridge.online && (bridge.recover || !(port & HPCS_PE));
    /* 仅检测已提交但一直没有完成/NAK 的中断 IN。鼠标静止返回 NAK 是正常情况。 */
    uint8_t ep = bridge.mouse_ep;
    if (bridge.configured && !bridge.suspended && ep && bridge.in[ep].running &&
        (int32_t)(now - mouse_started) >= 500 &&
        h.host.pipe[PIPE_IN(ep)].urb_state == URB_IDLE) lost = true;
    if (removed || !(port & HPCS_PCST) || lost) {
        bool cleanup = bridge.online || removed;
        bridge.configured = false;
        if (bridge.online) {
            device_detach();
            bridge.online = false;
        }
        if (cleanup) {
            NVIC_DisableIRQ(USBHS0_IRQn);
            host_configure(false);
            usb_host_stop(&h);
            NVIC_EnableIRQ(USBHS0_IRQn);
            mouse_reset();
            control_mouse(false);
        }
        fusion_usb_diag.usb1_mbps = fusion_usb_diag.usb5_mbps = 0;
        fusion_usb_diag.vid = fusion_usb_diag.pid = 0;
        fusion_usb_diag.last_cycles = fusion_usb_diag.max_cycles = 0;
        hyperpolling_retry = 0;
        removed = waiting = false;
        return;
    }
    if (bridge.online) return;
    if (!waiting) { next_try = now + 120; waiting = true; }
    if ((int32_t)(now - next_try) < 0) return;
    memset(&bridge, 0, sizeof bridge);
    if (!enumerate()) {
        ++fusion_usb_diag.errors;
        fusion_usb_diag.vid = fusion_usb_diag.pid = fusion_usb_diag.usb1_mbps = 0;
        next_try = board_millis() + 1000;
        return;
    }
    fusion_usb_diag.last_cycles = fusion_usb_diag.max_cycles = 0;
    if (!device_start()) {
        ++fusion_usb_diag.errors;
        removed = true;
        return;
    }
    ++fusion_usb_diag.enumerations;
    bridge.online = true;
}

void host_configure(bool on)
{
    for (unsigned ep = 1; ep < ENDPOINTS; ++ep) {
        for (unsigned dir = 0; dir < 2; ++dir) {
            endpoint *e = dir ? &bridge.in[ep] : &bridge.out[ep];
            uint8_t ch = dir ? PIPE_IN(ep) : PIPE_OUT(ep);
            if (!e->mps) continue;
            if (e->running) usb_pipe_halt(&h, ch);
            e->running = e->pending = e->busy = e->halted = false;
            e->pid = 0;
            e->due = frame;
            if (on) open_pipe(ch, 1, ep, dir, e->mps);
        }
    }
    /*
     * The vendor host driver stops an interrupt-IN channel after a NAK and
     * reports URB_NOTREADY from the channel interrupt.  USBHS0 SOF was
     * disabled by usb_host_init(), so without a later USB5 event there would
     * be no call to host_service() to submit the next interval transfer.
     * This is especially visible with a stationary mouse: the first poll
     * returns NAK and all later motion is then lost.
     *
     * Keep SOF disabled until USB5 is configured to avoid an idle interrupt
     * stream while the PC has not opened the proxy yet.  Once configured,
     * each SOF gives host_service() a chance to re-submit a due endpoint.
     */
    if (on) {
        h.regs.gr->GINTEN |= GINTEN_SOFIE;
        NVIC_SetPendingIRQ(USBHS0_IRQn);
    } else {
        h.regs.gr->GINTEN &= ~GINTEN_SOFIE;
    }
}

static bool can_submit(const endpoint *e)
{
    return (int32_t)(frame - e->due) >= 0 &&
           (h.regs.hr->HPTFQSTAT & HPTFQSTAT_PTXREQS);
}

static uint32_t next_frame(const endpoint *e)
{
    return frame + (speed == PORT_SPEED_HIGH ? 1u << (USB_MIN(e->interval, 16) - 1) : e->interval);
}

static void service_in(uint8_t ep)
{
    endpoint *e = &bridge.in[ep];
    uint8_t ch = PIPE_IN(ep);
    usb_pipe *p = &h.host.pipe[ch];
    if (!e->mps || e->halted) return;
    if (e->running && p->urb_state != URB_IDLE) {
        e->running = false;
        if (p->urb_state == URB_STALL) {
            device_halt(ep, true);
            return;
        }
        if (p->urb_state == URB_DONE) {
            e->received = DWT->CYCCNT;
            e->pid ^= 1u;
            e->len = (uint8_t)h.host.backup_xfercount[ch];
            e->pending = true;
            if (e->busy) ++fusion_usb_diag.deferrals;
        } else if (p->urb_state == URB_NOTREADY) {
            /*
             * 只有 USB1 明确返回 NAK，才能判定本轮没有原始报告。
             * 融合位移和定时连点在这里补发，避免 USB5 的轮询或 MCU 前台循环
             * 抢在真实鼠标报告完成之前改变输出时序。
             */
            if (ep == bridge.mouse_ep) (void)bridge_send_idle(ep);
        } else ++fusion_usb_diag.errors;
    }
    if (e->pending && bridge.suspended && ep == bridge.mouse_ep) {
        if (mouse_suspended_input(e->data, e->len)) device_activity();
        e->pending = false;
    }
    if (e->pending && !e->busy && !bridge.suspended) {
        if (ep == bridge.mouse_ep) mouse_input(e->data, e->len, board_millis());
        device_send(ep, e->data, e->len);
        e->pending = false;
        ++fusion_usb_diag.in_reports;
        if (ep == bridge.mouse_ep) {
            uint32_t cycles = DWT->CYCCNT - e->received;
            fusion_usb_diag.last_cycles = cycles;
            if (cycles > fusion_usb_diag.max_cycles) fusion_usb_diag.max_cycles = cycles;
        }
    }
    /* USB5 忙时允许最多一帧在 e->pending 中等待，保持按键释放不丢失。 */
    if (!e->running && !e->pending && can_submit(e)) {
        e->running = true;
        if (ep == bridge.mouse_ep) mouse_started = board_millis();
        e->due = next_frame(e);
        submit(ch, e->pid ? PIPE_DPID_DATA1 : PIPE_DPID_DATA0, e->data, e->mps);
    }
}

static void service_out(uint8_t ep)
{
    endpoint *e = &bridge.out[ep];
    if (!e->mps || !e->pending || e->halted) return;
    uint8_t ch = PIPE_OUT(ep);
    usb_pipe *p = &h.host.pipe[ch];
    if (e->running && p->urb_state != URB_IDLE) {
        e->running = false;
        if (p->urb_state == URB_STALL) {
            device_halt(ep, false);
            return;
        }
        if (p->urb_state == URB_DONE) {
            e->pid ^= 1u;
            e->pending = false;
            ++fusion_usb_diag.out_reports;
            device_receive(ep);
        } else if (p->urb_state != URB_NOTREADY) ++fusion_usb_diag.errors;
    }
    if (e->pending && !e->running && can_submit(e) &&
        (h.regs.hr->HPTFQSTAT & HPTFQSTAT_PTXFS) >= (e->len + 3u) / 4u) {
        e->running = true;
        e->due = next_frame(e);
        submit(ch, e->pid ? PIPE_DPID_DATA1 : PIPE_DPID_DATA0, e->data, e->len);
    }
}

void host_service(void)
{
    uint16_t now = (uint16_t)usb_curframe_get(&h);
    frame += (now - last_frame) & 0x3ffu;
    last_frame = now;
    if (bridge.mouse_ep) service_in(bridge.mouse_ep);
    for (uint8_t ep = 1; ep < ENDPOINTS; ++ep) {
        if (ep != bridge.mouse_ep) service_in(ep);
        service_out(ep);
    }
}
