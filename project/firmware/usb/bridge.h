#ifndef FUSION_BRIDGE_H
#define FUSION_BRIDGE_H
#include <stdint.h>
#include <stdbool.h>
#include "drv_usb_core.h"

#define CTRL_MAX 1024u
#define REPORT_MAX 64u
#define ENDPOINTS 8u
#define INTERFACES 8u
#define PIPE_IN(ep) ((ep) + 1u)
#define PIPE_OUT(ep) ((ep) + 8u)

typedef struct {
    uint8_t mps, iface, interval;
    uint8_t data[REPORT_MAX] __attribute__((aligned(4)));
    uint8_t pid, len;
    uint32_t due, received;
    bool running, pending, busy, halted;
} endpoint;

typedef struct {
    uint8_t device[20], config[CTRL_MAX];
    uint16_t length, report_len[INTERFACES];
    uint8_t mouse_ep;
    endpoint in[ENDPOINTS], out[ENDPOINTS];
    volatile bool online, configured, suspended, recover;
} bridge_state;

typedef struct {
    uint32_t usb1_mbps, usb5_mbps, vid, pid, in_reports, out_reports, injected;
    uint32_t control_failures, errors, enumerations, last_cycles, max_cycles, deferrals;
} usb_stats;
extern volatile usb_stats fusion_usb_diag;
extern bridge_state bridge;
void bridge_init(void);
void bridge_poll(uint32_t now);
/*
 * 在 USB1 鼠标 IN 明确返回 NAK 后，按当前模板补发一帧融合位移。
 * 这样补偿帧不会抢在真实鼠标报告或 USB1 轮询完成之前进入 USB5。
 */
bool bridge_send_idle(uint8_t ep);
void bridge_service(void);
usb_status bridge_core(usb_core_driver *core, uint32_t port, uint32_t speed);
bool host_start(void);
void host_poll(uint32_t now);
void host_configure(bool on);
int host_control(usb_req request, uint8_t *data);
void host_service(void);
bool device_start(void);
void device_detach(void);
void device_poll(void);
void device_activity(void);
void device_send(uint8_t ep, const uint8_t *data, uint8_t length);
void device_receive(uint8_t ep);
void device_halt(uint8_t ep, bool in);
#endif
