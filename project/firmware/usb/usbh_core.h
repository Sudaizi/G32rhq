#ifndef FUSION_USBH_CORE_H
#define FUSION_USBH_CORE_H
/* 驱动中断层仅需要控制传输的 OUT 状态阶段标记。 */
enum { CTL_DATA, CTL_STATUS_OUT };
typedef struct { struct { uint8_t ctl_state; } control; } usbh_host;
#endif
