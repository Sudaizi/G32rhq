#include "stream.h"

static stream_step ring[STREAM_CAPACITY];
static uint32_t head, tail, count, start_ms;
static int32_t carry_x, carry_y;
static bool anchored;

void stream_reset(void)
{
    head = tail = count = start_ms = 0;
    carry_x = carry_y = 0;
    anchored = false;
}

void stream_flush(void)
{
    stream_reset();
}

bool stream_append(uint32_t now_ms, uint16_t t, int16_t dx, int16_t dy)
{
    if (count >= STREAM_CAPACITY) return false;
    if (!anchored) {
        anchored = true;
        start_ms = now_ms;
    }
    ring[tail] = (stream_step){t, dx, dy};
    tail = (tail + 1u) % STREAM_CAPACITY;
    ++count;
    return true;
}

void stream_discard_before(uint16_t t)
{
    while (count && ring[head].t < t) {
        head = (head + 1u) % STREAM_CAPACITY;
        --count;
    }
    if (!count && !carry_x && !carry_y) anchored = false;
}

bool stream_tick(uint32_t now_ms, int16_t *dx, int16_t *dy)
{
    if (dx) *dx = 0;
    if (dy) *dy = 0;
    if (!count && !carry_x && !carry_y) {
        anchored = false;
        return false;
    }
    if (!anchored) return false;
    uint32_t elapsed = now_ms - start_ms;
    int32_t sum_x = carry_x, sum_y = carry_y;
    carry_x = carry_y = 0;
    while (count && (uint32_t)ring[head].t <= elapsed) {
        sum_x += ring[head].dx;
        sum_y += ring[head].dy;
        head = (head + 1u) % STREAM_CAPACITY;
        --count;
    }
    int32_t out_x = sum_x > 127 ? 127 : sum_x < -127 ? -127 : sum_x;
    int32_t out_y = sum_y > 127 ? 127 : sum_y < -127 ? -127 : sum_y;
    carry_x = sum_x - out_x;
    carry_y = sum_y - out_y;
    if (!count && !carry_x && !carry_y) anchored = false;
    if (!out_x && !out_y) return false;
    if (dx) *dx = (int16_t)out_x;
    if (dy) *dy = (int16_t)out_y;
    return true;
}

uint32_t stream_pending(void)
{
    return count;
}
