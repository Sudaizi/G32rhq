#ifndef FUSION_STREAM_H
#define FUSION_STREAM_H

#include <stdbool.h>
#include <stdint.h>

/* 数据融合接口的定时位移队列。
 * 上位机一次可下发整段轨迹，每个事件带相对起始时刻的毫秒时间戳；
 * MCU 在 1 ms 节拍内按时间取出位移并合入原始鼠标报告。 */
#define STREAM_CAPACITY 8192u
#define STREAM_BATCH_MAX 160u

typedef struct {
    uint16_t t;
    int16_t dx, dy;
} stream_step;

void stream_reset(void);
void stream_flush(void);
bool stream_append(uint32_t now_ms, uint16_t t, int16_t dx, int16_t dy);
void stream_discard_before(uint16_t t);
bool stream_tick(uint32_t now_ms, int16_t *dx, int16_t *dy);
uint32_t stream_pending(void);

#endif
