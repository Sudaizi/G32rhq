#ifndef FUSION_CLICK_H
#define FUSION_CLICK_H

#include <stdbool.h>
#include <stdint.h>

/* mode 与 TRACK 一致。rpm == 0 只用于表示未启用。 */
typedef struct {
    uint32_t mode, rpm, hold_ms, limit_ms;
} click_config;

typedef struct {
    click_config config;
    uint32_t count;
    uint32_t min_ms, max_ms, last_ms; /* 两次按下的计划范围及最近实际调度间隔 */
    bool active, down;
} click_status;

void click_init(uint32_t seed);
void click_reset(void);
bool click_valid(const click_config *config);
/* NULL 表示关闭。返回 true 时需同时结束本次轨迹，等待实体左键松开。 */
bool click_configure(const click_config *config);
bool click_expire(uint32_t now);
bool click_enabled(void);
bool click_active(void);
bool click_captured(void);
void click_snapshot(click_status *out);
/* 只有实体报告可以开始新一轮，输出调度每次最多推进一个边沿。 */
void click_buttons(uint8_t buttons, uint32_t now);
bool click_level(void);
bool click_output(uint32_t now);

#endif
