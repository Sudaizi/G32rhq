#include "click.h"
#include <stddef.h>

enum {
    MIN_UP_MS = 8, MAX_RPM = 3000, MS_PER_MINUTE = 60000,
    /* 按下到按下的时间，参考数据和取整规则见 docs/udp-click.md。 */
    FAST_MS = 80, TYPICAL_MS = 158, MAX_JITTER_MS = 8
};

static click_status state;
static uint32_t start, last_down, last_up, interval;
static uint32_t click_rng;
static uint8_t physical;
static bool wait_release;

void click_reset(void)
{
    state = (click_status){0};
    physical = 0;
    wait_release = false;
}

void click_init(uint32_t seed)
{
    click_reset();
    click_rng = seed ^ 0xD1B54A35u;
}

/* 独立于位移抖动。每次按下取一次样，按键松开、重复配置、查询均不重置序列。 */
static uint32_t next_interval(void)
{
    uint32_t x = click_rng ? click_rng : 0xA341316Cu;
    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    click_rng = x;
    uint32_t span = state.max_ms - state.min_ms + 1u;
    return state.min_ms + (uint32_t)(((uint64_t)x * span) >> 32);
}

bool click_enabled(void) { return state.config.rpm != 0; }
bool click_active(void) { return state.active; }
bool click_captured(void) { return state.active || wait_release; }
void click_snapshot(click_status *out) { *out = state; }

bool click_valid(const click_config *c)
{
    return c && c->mode <= 1 && c->rpm && c->rpm <= MAX_RPM &&
           c->hold_ms && c->hold_ms <= MS_PER_MINUTE / c->rpm - MIN_UP_MS &&
           c->limit_ms <= 65535u;
}

/* 取消时保持左键抬起直到真实松手，避免在两拍之间恢复透传而多点一次。 */
static bool cancel(void)
{
    if (!state.active) return false;
    state.active = state.down = false;
    wait_release = true;
    return true;
}

bool click_configure(const click_config *c)
{
    const click_config *old = &state.config;
    if (c && c->mode == old->mode && c->rpm == old->rpm &&
        c->hold_ms == old->hold_ms && c->limit_ms == old->limit_ms) return false;
    bool interrupted = cancel();
    state = (click_status){0};
    if (click_valid(c)) {
        state.config = *c;
        /* RPM 是上限。向上取整后只增加等待时间，绝不抢在设定周期之前。 */
        uint32_t base = (MS_PER_MINUTE + c->rpm - 1u) / c->rpm;
        if (base < FAST_MS) base = FAST_MS;
        uint32_t jitter = (base + 10u) / 20u; /* 约 5%，四舍五入到毫秒 */
        if (jitter > MAX_JITTER_MS) jitter = MAX_JITTER_MS;
        /* 保留用户主动配置的慢速档，避免把慢速强行加快到参考范围。 */
        if (base < TYPICAL_MS && base + jitter > TYPICAL_MS)
            jitter = TYPICAL_MS - base;
        state.min_ms = base;
        state.max_ms = base + jitter;
    }
    return interrupted;
}

bool click_expire(uint32_t now)
{
    return state.active && state.config.limit_ms &&
           now - start >= state.config.limit_ms && cancel();
}

static void press(uint32_t now)
{
    state.down = true;
    state.last_ms = state.count ? now - last_down : 0;
    ++state.count;
    last_down = now;
    /* USB 忙时从实际输出重新计时，绝不补发积压点击。 */
    interval = next_interval();
}

void click_buttons(uint8_t buttons, uint32_t now)
{
    uint8_t previous = physical;
    physical = buttons;
    if (!(buttons & 1u)) {
        state.active = state.down = wait_release = false;
        return;
    }
    if (!click_enabled() || wait_release) return;
    if (!state.config.mode && !(buttons & 2u)) {
        cancel();
        return;
    }
    if (!(previous & 1u) && (state.config.mode || (previous & 2u))) {
        state.active = true;
        state.count = 0;
        start = now;
        click_rng ^= now * 0x9E3779B9u;
        press(now);
    }
}

bool click_level(void)
{
    return state.active ? state.down : (!wait_release && (physical & 1u));
}

bool click_output(uint32_t now)
{
    if (!state.active) return click_level();
    if (state.down) {
        if (now - last_down >= state.config.hold_ms) {
            state.down = false;
            last_up = now;
        }
    } else if (now - last_down >= interval && now - last_up >= MIN_UP_MS) {
        press(now);
    }
    return state.down;
}
