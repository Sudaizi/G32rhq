#ifndef FUSION_MOUSE_REPORT_H
#define FUSION_MOUSE_REPORT_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* 每次解析将丢弃旧布局。只在当前设备的目标接口启用补偿。 */
bool mouse_parse(const uint8_t *descriptor, size_t len);
/* USB 总线复位时清空静止模板和连点状态，保留本接口的报告布局。 */
void mouse_reset(void);
/* 确认上行端点可发送后调用。按需叠加 X/Y 增量及本地连点的左键状态。 */
void mouse_input(uint8_t *data, size_t len, uint32_t now);
/* USB5 挂起时只跟踪最新按键状态，丢弃位移和滚轮。 */
bool mouse_suspended_input(const uint8_t *data, size_t len);
bool mouse_resync_needed(const uint8_t *data, size_t len);
size_t mouse_resume(uint8_t *dst, size_t cap);
/* 鼠标端点返回 NAK 后按需补发位移或按键边沿。0 表示无需发送。 */
size_t mouse_idle(uint8_t *dst, size_t cap, uint32_t now);

#endif
