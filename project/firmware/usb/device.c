#include "bridge.h"
#include "board.h"
#include "control.h"
#include "mouse_report.h"
#include "drv_usbd_int.h"
#include "usbd_transc.h"
#include <string.h>

/* USB5 (USBHS1)。PC 与鼠标各自拥有独立的总线地址和 EP0 包长。 */
static usb_core_driver d;
static usb_class_core callbacks;
static uint8_t tx[ENDPOINTS][REPORT_MAX] __attribute__((aligned(4)));
static uint8_t control_data[CTRL_MAX] __attribute__((aligned(4)));
static uint8_t rx_packet[64] __attribute__((aligned(4)));
static uint8_t reply[CTRL_MAX] __attribute__((aligned(4)));
static volatile uint32_t generation;
static volatile bool pending;
static volatile bool wake_requested;
static volatile uint32_t suspended_at;
static volatile uint8_t cancel_ep;
static usb_req request;
static uint16_t transferred, total;
static bool zlp;
static uint8_t mouse_interface;
static bool boot;
static uint8_t ep0_mps = 64;
static bool device_high_speed;

#define RAZER_VID                  0x1532u
#define RAZER_HYPERPOLLING_PID     0x00B3u
#define RAZER_FEATURE_RETRIES      5u
#define RAZER_FEATURE_RETRY_MS     10u
#define RAZER_CMD_BUSY             0x01u
#define RAZER_CMD_SUCCESS          0x02u

/* OpenRazer repeats the complete SET_REPORT/GET_REPORT transaction when the
 * receiver says that the wireless mouse is still busy.  Keep the last command
 * so a GET_REPORT retry can reproduce that transaction instead of reading the
 * old response repeatedly. */
static usb_req razer_set_request;
static uint8_t razer_set_data[90] __attribute__((aligned(4)));
static bool razer_set_valid;

static void send_packet(uint8_t ep, uint8_t *data, unsigned length)
{
    usb_transc *t = &d.dev.transc_in[ep];
    t->xfer_buf = data;
    t->xfer_len = length;
    t->xfer_count = 0;
    usb_transc_inxfer(&d, t);
    /* 中断端点均为单包。FIFO 有空间时在同一次 IRQ 中写完，不再等 TXFE。 */
    if (ep && length &&
        (d.regs.er_in[ep]->DIEPTFSTAT & DIEPTFSTAT_IEPTFS) >= (length + 3u) / 4u) {
        d.regs.dr->DIEPFEINTEN &= ~(1u << ep);
        usb_txfifo_write(&d.regs, data, ep, (uint16_t)length);
        t->xfer_count = length;
    }
}

static void recv_packet(uint8_t ep, uint8_t *data, unsigned length)
{
    usb_transc *t = &d.dev.transc_out[ep];
    t->xfer_buf = data;
    t->xfer_len = length;
    t->xfer_count = 0;
    usb_transc_outxfer(&d, t);
}

void device_send(uint8_t ep, const uint8_t *data, uint8_t n)
{
    bridge.in[ep].busy = true;
    memcpy(tx[ep], data, n);
    send_packet(ep, tx[ep], n);
}

void device_receive(uint8_t ep)
{
    recv_packet(ep, bridge.out[ep].data, bridge.out[ep].mps);
}

/* 将鼠标的端点停顿传给电脑。已排入 USB5 FIFO 的前一份报告先正常交付。 */
void device_halt(uint8_t ep, bool in)
{
    endpoint *e = &(in ? bridge.in : bridge.out)[ep];
    e->halted = true;
    e->pending = false;
    if (!in || !e->busy)
        usb_transc_stall(&d, in ? &d.dev.transc_in[ep] : &d.dev.transc_out[ep]);
}

static void set_configuration(bool on)
{
    bridge.configured = false;
    bridge.suspended = wake_requested = false;
    cancel_ep = 0;
    d.dev.pm.dev_remote_wakeup = 0;
    host_configure(on);
    for (uint8_t ep = 1; ep < ENDPOINTS; ++ep) {
        for (unsigned dir = 0; dir < 2; ++dir) {
            endpoint *e = dir ? &bridge.in[ep] : &bridge.out[ep];
            if (!e->mps) continue;
            usb_transc *t = dir ? &d.dev.transc_in[ep] : &d.dev.transc_out[ep];
            if (t->max_len) usb_transc_deactivate(&d, t);
            *t = (usb_transc){ .ep_addr = {.num = ep, .dir = dir},
                               .ep_type = USB_EPTYPE_INTR, .max_len = e->mps };
            if (on) {
                usb_transc_active(&d, t);
                if (!dir) device_receive(ep);
            }
        }
    }
    d.dev.cur_status = on ? USBD_CONFIGURED : USBD_ADDRESSED;
    boot = false;
    mouse_reset();
    control_mouse(on && bridge.mouse_ep);
    bridge.configured = on;
}

static void failed(void)
{
    ++fusion_usb_diag.control_failures;
    d.dev.control.ctl_state = USB_CTL_IDLE;
    usb_transc_stall(&d, &d.dev.transc_in[0]);
    usb_transc_stall(&d, &d.dev.transc_out[0]);
    usb_ctlep_startout(&d);
}

static void next_in(void)
{
    if (transferred < total || zlp) {
        uint16_t n = USB_MIN(ep0_mps, (unsigned)(total - transferred));
        if (!n) zlp = false;
        d.dev.control.ctl_state = USB_CTL_DATA_IN;
        send_packet(0, control_data + transferred, n);
        transferred += n;
    } else {
        d.dev.control.ctl_state = USB_CTL_STATUS_OUT;
        recv_packet(0, rx_packet, 0);
    }
}

static void status_in(void)
{
    d.dev.control.ctl_state = USB_CTL_STATUS_IN;
    send_packet(0, control_data, 0);
}

void usbd_setup_transc(usb_core_driver *core)
{
    ++generation;
    pending = false;
    request = core->dev.control.req;
    transferred = 0;
    core->dev.control.ctl_state = USB_CTL_IDLE;
    if (request.wLength > CTRL_MAX) { failed(); return; }
    if (request.bmRequestType == 0 && request.bRequest == 5 && !request.wLength) {
        if (request.wValue > 127) { failed(); return; }
        usb_devaddr_set(&d, (uint8_t)request.wValue);
        d.dev.cur_status = USBD_ADDRESSED;
        status_in();
    } else if (!(request.bmRequestType & 128u) && request.wLength) {
        d.dev.control.ctl_state = USB_CTL_DATA_OUT;
        recv_packet(0, rx_packet, ep0_mps);
    } else {
        pending = true;
        __SEV();
    }
}

void usbd_in_transc(usb_core_driver *core, uint8_t ep)
{
    if (ep) {
        if (ep < ENDPOINTS && ep != cancel_ep) {
            bridge.in[ep].busy = false;
            if (bridge.in[ep].halted) usb_transc_stall(&d, &d.dev.transc_in[ep]);
            /* 输出帧已交付后，尽快恢复 USB1 的下一次轮询。 */
            NVIC_SetPendingIRQ(USBHS0_IRQn);
        }
    } else if (core->dev.control.ctl_state == USB_CTL_DATA_IN) next_in();
    else if (core->dev.control.ctl_state == USB_CTL_STATUS_IN) {
        core->dev.control.ctl_state = USB_CTL_IDLE;
        usb_ctlep_startout(core);
    }
}

void usbd_out_transc(usb_core_driver *core, uint8_t ep)
{
    uint32_t n = core->dev.transc_out[ep].xfer_count;
    if (ep) {
        if (ep < ENDPOINTS && n <= bridge.out[ep].mps) {
            bridge.out[ep].len = (uint8_t)n;
            bridge.out[ep].pending = true;
        }
    } else if (core->dev.control.ctl_state == USB_CTL_DATA_OUT) {
        if (!n || n > ep0_mps || transferred + n > request.wLength) { failed(); return; }
        memcpy(control_data + transferred, rx_packet, n);
        transferred += n;
        if (transferred == request.wLength) {
            core->dev.control.ctl_state = USB_CTL_IDLE;
            pending = true;
            __SEV();
        } else if (n == ep0_mps) recv_packet(0, rx_packet, ep0_mps);
        else failed();
    } else if (core->dev.control.ctl_state == USB_CTL_STATUS_OUT) {
        core->dev.control.ctl_state = USB_CTL_IDLE;
        usb_ctlep_startout(core);
    }
}

/* 仅转换与总线速度有关的字段。保留 VID/PID、接口号、报告和字符串。 */
static int configuration_descriptor(usb_req r)
{
    bool same_speed = device_high_speed == (fusion_usb_diag.usb1_mbps == 480u);
    bool hs = device_high_speed;
    if (r.wValue == 0x700) hs = !hs;
    memcpy(reply, bridge.config, bridge.length);
    reply[1] = r.wValue >> 8;
    if (same_speed && r.wValue == 0x200) return USB_MIN(r.wLength, bridge.length);
    for (unsigned i = 0; i < bridge.length; i += reply[i]) {
        if (reply[i + 1] != 5) continue;
        unsigned interval = reply[i + 6];
        if (hs && (reply[i + 2] == (0x80u | bridge.mouse_ep) ||
                   fusion_usb_diag.usb1_mbps != 480)) {
            /* 高速鼠标 IN 每微帧可取一次，降低静止补帧占用端点时的等待。
             * USB1 仍严格使用实际鼠标声明的轮询间隔。 */
            reply[i + 6] = 1;
        } else if (!hs && fusion_usb_diag.usb1_mbps == 480) {
            unsigned frames = (1u << (USB_MIN(interval, 16) - 1)) / 8;
            reply[i + 6] = frames ? USB_MIN(frames, 255) : 1;
        }
    }
    return USB_MIN(r.wLength, bridge.length);
}

static bool is_razer_feature_request(usb_req r)
{
    bool set = r.bmRequestType == 0x21u && r.bRequest == 9u;
    bool get = r.bmRequestType == 0xA1u && r.bRequest == 1u;
    return fusion_usb_diag.vid == RAZER_VID &&
           fusion_usb_diag.pid == RAZER_HYPERPOLLING_PID &&
           (set || get) && (r.wValue >> 8) == 3u && r.wIndex == 0u &&
           r.wLength == sizeof razer_set_data;
}

static int proxy_host_control(usb_req r)
{
    bool feature = is_razer_feature_request(r);
    bool get = feature && r.bmRequestType == 0xA1u;
    unsigned tries = feature ? RAZER_FEATURE_RETRIES : 1u;
    int n = -1;
    for (unsigned i = 0; i < tries; ++i) {
        if (get && i && razer_set_valid) {
            /* Reissue the command before asking for its response.  The 60 ms
             * wait is applied inside host_control() to this SET_REPORT. */
            if (host_control(razer_set_request, razer_set_data) !=
                (int)razer_set_request.wLength)
                continue;
        }
        n = host_control(r, reply);
        if (n != (int)r.wLength) {
            if (i + 1u < tries) usb_mdelay(RAZER_FEATURE_RETRY_MS);
            continue;
        }
        if (!get || reply[0] == RAZER_CMD_SUCCESS) return n;
        /* 0x01 means the receiver is still servicing the wireless command.
         * Other statuses are returned after the final attempt so Synapse can
         * report the device's actual error. */
        if (reply[0] != RAZER_CMD_BUSY) return n;
        if (i + 1u < tries) usb_mdelay(RAZER_FEATURE_RETRY_MS);
    }
    return n;
}

static int respond(usb_req r)
{
    if (r.bmRequestType == 0x80 && r.bRequest == 6) {
        if (r.wValue == 0x100) {
            memcpy(reply, bridge.device, 18);
            return USB_MIN(r.wLength, 18);
        }
        if (r.wValue == 0x200 || r.wValue == 0x700) return configuration_descriptor(r);
    }
    if (r.bmRequestType == 0x80 && r.bRequest == 8 && r.wLength == 1) {
        reply[0] = bridge.configured ? bridge.config[5] : 0;
        return 1;
    }
    if (r.bmRequestType == 0 && r.bRequest == 9) {
        if (r.wLength || (r.wValue && r.wValue != bridge.config[5])) return -1;
        bridge.configured = false;
        host_configure(false);
    }
    /* 包括 HID GET/SET_REPORT、GET/SET_IDLE、SET_PROTOCOL 和厂商请求。 */
    return proxy_host_control(r);
}

void device_activity(void)
{
    if (bridge.suspended && d.dev.pm.dev_remote_wakeup) {
        wake_requested = true;
        __SEV();
    }
}

/* 仅丢弃尚未交付的鼠标 IN，避免恢复后先重放旧位移。保留 DATA PID。
 * 关闭端点需要硬件确认，留给后续中断或前台检查，不在 USB IRQ 等待。 */
static void finish_cancel(void)
{
    uint8_t ep = cancel_ep;
    if (!ep) return;
    if (d.regs.er_in[ep]->DIEPCTL & DEPCTL_EPEN) {
        if (board_millis() - suspended_at < 10u) return;
        bridge.recover = true;
    } else if (usb_txfifo_flush(&d.regs, ep) != USB_OK) {
        bridge.recover = true;
    } else {
        d.regs.er_in[ep]->DIEPINTF = DIEPINTF_TF | DIEPINTF_EPDIS;
        bridge.in[ep].busy = false;
    }
    if (bridge.recover) {
        bridge.configured = false;
        ++fusion_usb_diag.errors;
    }
    cancel_ep = 0;
}

void device_poll(void)
{
    if (cancel_ep) {
        NVIC_DisableIRQ(USBHS1_IRQn);
        finish_cancel();
        NVIC_EnableIRQ(USBHS1_IRQn);
    }
    /* 只有 PC 明确允许唤醒后才响应物理输入。SDK 的 5 ms 信号在前台发出。 */
    if (wake_requested && bridge.suspended && board_millis() - suspended_at >= 6u) {
        wake_requested = false;
        usb_rwkup_active(&d);
    }
    if (!pending) return;
    NVIC_DisableIRQ(USBHS1_IRQn);
    if (!pending) {
        NVIC_EnableIRQ(USBHS1_IRQn);
        return;
    }
    usb_req r = request;
    uint32_t token = generation;
    pending = false;
    if (!(r.bmRequestType & 128u)) memcpy(reply, control_data, r.wLength);
    NVIC_EnableIRQ(USBHS1_IRQn);
    if (is_razer_feature_request(r) && r.bmRequestType == 0x21u) {
        razer_set_request = r;
        memcpy(razer_set_data, reply, sizeof razer_set_data);
        razer_set_valid = true;
    }
    int n = respond(r);
    NVIC_DisableIRQ(USBHS1_IRQn);
    if (token == generation) {
        if (n < 0 || n > r.wLength) failed();
        else if ((r.bmRequestType & 128u) && r.wLength) {
            memcpy(control_data, reply, (size_t)n);
            transferred = 0;
            total = (uint16_t)n;
            zlp = total < r.wLength && !(total % ep0_mps);
            next_in();
        } else {
            NVIC_DisableIRQ(USBHS0_IRQn);
            if (r.bmRequestType == 0 && r.bRequest == 9) set_configuration(r.wValue != 0);
            if (r.bmRequestType == 0 && (r.bRequest == 1 || r.bRequest == 3) &&
                r.wValue == 1 && !r.wIndex && !r.wLength)
                d.dev.pm.dev_remote_wakeup = (r.bRequest == 3 && (bridge.config[7] & 0x20u));
            if (r.bmRequestType == 0x21 && r.bRequest == 11 && r.wIndex == mouse_interface) {
                boot = !r.wValue;
                mouse_reset();
                control_mouse(bridge.configured && !bridge.suspended && bridge.mouse_ep && !boot);
            }
            if (r.bmRequestType == 2 && r.bRequest == 1 && !r.wValue) {
                unsigned ep = r.wIndex & 127u;
                if (ep && ep < ENDPOINTS) {
                    bool in = (r.wIndex & 128u) != 0;
                    endpoint *e = &(in ? bridge.in : bridge.out)[ep];
                    if (e->mps) {
                        bool halted = e->halted;
                        e->pid = 0;
                        e->halted = false;
                        usb_transc_clrstall(&d, in ? &d.dev.transc_in[ep] : &d.dev.transc_out[ep]);
                        if (halted && !in) device_receive(ep);
                    }
                }
            }
            NVIC_EnableIRQ(USBHS0_IRQn);
            status_in();
        }
    }
    NVIC_EnableIRQ(USBHS1_IRQn);
}

void USBHS1_IRQHandler(void)
{
    uint32_t events = usbd_isr(&d);
    if (events & GINTF_RST) {
        pending = false;
        ++generation;
        bridge.configured = false;
        bridge.suspended = wake_requested = false;
        cancel_ep = 0;
        d.dev.pm.dev_remote_wakeup = 0;
        fusion_usb_diag.usb5_mbps = 0;
        mouse_reset();
        control_mouse(false);
        /* USB5 reset invalidates the proxy configuration and its host pipes.
         * Stop the SOF-driven USB1 scheduler until the PC configures USB5
         * again, otherwise the old endpoints would keep generating IRQs. */
        host_configure(false);
    }
    if (events & GINTF_ENUMFIF)
        fusion_usb_diag.usb5_mbps = device_high_speed ? 480 : 12;
    if ((events & GINTF_SP) && bridge.configured && !bridge.suspended) {
        bridge.suspended = true;
        suspended_at = board_millis();
        wake_requested = false;
        control_mouse(false);
        uint8_t ep = bridge.mouse_ep;
        if (ep && !boot && bridge.in[ep].busy &&
            mouse_resync_needed(tx[ep], d.dev.transc_in[ep].xfer_len)) {
            cancel_ep = ep;
            d.regs.dr->DIEPFEINTEN &= ~(1u << ep);
            if (d.regs.er_in[ep]->DIEPCTL & DEPCTL_EPEN)
                d.regs.er_in[ep]->DIEPCTL |= DEPCTL_SNAK | DEPCTL_EPD;
        }
    }
    if (cancel_ep) finish_cancel();
    if ((events & GINTF_WKUPIF) && bridge.suspended) {
        bridge.suspended = wake_requested = false;
        control_mouse(bridge.configured && bridge.mouse_ep && !boot);
    }
    bridge_service();
}

bool device_start(void)
{
    pending = boot = wake_requested = false;
    cancel_ep = 0;
    razer_set_valid = false;
    mouse_interface = bridge.in[bridge.mouse_ep].iface;
    /* USB5 与真实鼠标保持同一总线速度，避免描述符或枚举速度与直连不一致。 */
    device_high_speed = fusion_usb_diag.usb1_mbps == 480u;
    uint8_t mps = bridge.device[7];
    if (mps != 8 && mps != 16 && mps != 32 && mps != 64)
        mps = device_high_speed ? 64 : 8;
    ep0_mps = mps;
    d.dev.class_core = &callbacks;
    if (bridge_core(&d, USBHS1, device_high_speed ? USB_SPEED_HIGH : USB_SPEED_FULL) != USB_OK)
        return false;
    usb_dev_disconnect(&d);
    if (usb_devcore_init(&d) != USB_OK) return false;
    d.dev.transc_in[0].max_len = ep0_mps;
    d.dev.transc_out[0].max_len = ep0_mps;
    fusion_usb_diag.usb5_mbps = device_high_speed ? 480 : 12;
    /* 不需要 USB5 SOF，调度时基来自 USB1。 */
    d.regs.gr->GINTEN &= ~GINTEN_SOFIE;
    NVIC_ClearPendingIRQ(USBHS1_IRQn);
    NVIC_EnableIRQ(USBHS1_IRQn);
    usb_globalint_enable(&d.regs);
    usb_dev_connect(&d);
    return true;
}

void device_detach(void)
{
    NVIC_DisableIRQ(USBHS1_IRQn);
    usb_globalint_disable(&d.regs);
    usb_dev_disconnect(&d);
    usb_dev_stop(&d);
    memset(&d, 0, sizeof d);
    pending = false;
    razer_set_valid = false;
}
