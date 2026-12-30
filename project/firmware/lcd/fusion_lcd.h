#ifndef FUSION_LCD_H
#define FUSION_LCD_H

#include <stdint.h>
#include <stdbool.h>

/* P024C135 横屏，FPC 朝左。模组方向或色序有差异时调 MADCTL。 */
#ifndef FUSION_LCD_MADCTL
#define FUSION_LCD_MADCTL 0xA8u
#endif
#ifndef FUSION_LCD_INVERT
#define FUSION_LCD_INVERT 1
#endif

/* 首帧后按需刷新按键和 UDP 共用的参数区。每次最多画一行。 */
void fusion_lcd_init(const char *ip, uint16_t port, const char *uuid);
bool fusion_lcd_poll(void);

#endif
