#ifndef FUSION_CONTROL_H
#define FUSION_CONTROL_H
#include <stdint.h>
#include <stddef.h>
#include <stdbool.h>

void control_init(const uint32_t uid[3]);
const char *control_uuid(void);
void control_peer(uint32_t ip, uint16_t port);
size_t control_handle(const uint8_t *src, size_t len, uint8_t *dst, size_t cap, uint32_t now_ms);
void control_mouse(bool attached);
void control_button_layout(uint8_t mask);
void control_link_down(void);
void control_tick(uint32_t now);
/* 仅在 USB 报告可发送时，消费板载轨迹或兼容模式的位移。 */
bool control_take(uint32_t now, int16_t *dx, int16_t *dy);
#endif
