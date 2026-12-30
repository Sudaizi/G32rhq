#include "noise.h"
#include "board.h"

enum { NOISE_RATIO_DEFAULT = 0, NOISE_TRIGGER_DEFAULT = NOISE_TRIGGER_MIN };

static noise_config settings = {NOISE_RATIO_DEFAULT, NOISE_TRIGGER_DEFAULT, 0};
static uint32_t random_state;
static uint32_t sequence;
static int16_t previous_x;
static int16_t previous_y;

static uint32_t next_random(void)
{
    uint32_t x = random_state;
    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    random_state = x ? x : 0x6D2B79F5u;
    return random_state;
}

void noise_init(const uint32_t uid[3])
{
    random_state = 0xA341316Cu;
    if (uid) random_state ^= uid[0] ^ (uid[1] << 7) ^ (uid[2] >> 3);
    settings.ratio = NOISE_RATIO_DEFAULT;
    settings.trigger_ms = NOISE_TRIGGER_DEFAULT;
    settings.selected = 0;
    noise_reset();
}

bool noise_set_config(uint32_t ratio, uint32_t trigger_ms)
{
    if (ratio > NOISE_RATIO_MAX || trigger_ms < NOISE_TRIGGER_MIN ||
        trigger_ms > NOISE_TRIGGER_MAX) return false;
    settings.ratio = (uint8_t)ratio;
    settings.trigger_ms = (uint8_t)trigger_ms;
    return true;
}

void noise_reset(void)
{
    sequence = 0;
    previous_x = previous_y = 0;
    random_state ^= 0x9E3779B9u;
}

void noise_get_config(noise_config *config)
{
    if (config) *config = settings;
}

uint8_t noise_trigger_ms(void) { return settings.trigger_ms; }

static bool change_ratio(int amount)
{
    int value = (int)settings.ratio + amount;
    if (value < 0) value = 0;
    if (value > NOISE_RATIO_MAX) value = NOISE_RATIO_MAX;
    if (value == settings.ratio) return false;
    settings.ratio = (uint8_t)value;
    return true;
}

static bool change_trigger(int amount)
{
    int value = (int)settings.trigger_ms + amount;
    if (value < NOISE_TRIGGER_MIN) value = NOISE_TRIGGER_MIN;
    if (value > NOISE_TRIGGER_MAX) value = NOISE_TRIGGER_MAX;
    if (value == settings.trigger_ms) return false;
    settings.trigger_ms = (uint8_t)value;
    return true;
}

bool noise_handle_keys(uint32_t events)
{
    bool changed = false;
    if (events & BOARD_KEY3_SHORT) {
        settings.selected ^= 1u;
        changed = true;
    }
    if (events & BOARD_KEY3_LONG) {
        if (settings.selected == 0) {
            changed |= change_ratio(NOISE_RATIO_DEFAULT - settings.ratio);
        } else {
            changed |= change_trigger(NOISE_TRIGGER_DEFAULT - settings.trigger_ms);
        }
    }
    int step = 0;
    if (events & BOARD_KEY1_PRESS) --step;
    if (events & BOARD_KEY2_PRESS) ++step;
    if (events & BOARD_KEY1_REPEAT) step -= 5;
    if (events & BOARD_KEY2_REPEAT) step += 5;
    if (step) changed |= settings.selected == 0 ? change_ratio(step) : change_trigger(step);
    return changed;
}

static uint32_t report_mix(const uint8_t *report, size_t len)
{
    uint32_t mix = 2166136261u;
    if (!report) return mix ^ (uint32_t)len;
    size_t limit = len < 16u ? len : 16u;
    for (size_t i = 0; i < limit; ++i) {
        mix ^= report[i];
        mix *= 16777619u;
    }
    return mix;
}

void noise_apply(int16_t *dx, int16_t *dy, const uint8_t *report, size_t len, uint32_t now)
{
    if (!dx || !dy || !settings.ratio || (!*dx && !*dy)) return;

    uint32_t ax = (uint32_t)(*dx < 0 ? -*dx : *dx);
    uint32_t ay = (uint32_t)(*dy < 0 ? -*dy : *dy);
    uint32_t base = ax > ay ? ax : ay;
    uint32_t amplitude = base * settings.ratio / 100u;
    /* Keep the integer result at or below max(abs(dx), abs(dy))*ratio/100.
     * Tiny source deltas therefore may legitimately produce no noise. */
    if (!amplitude) return;
    if (amplitude > 127u) amplitude = 127u;

    random_state ^= now + sequence * 0x9E3779B9u;
    random_state ^= report_mix(report, len);
    random_state ^= (uint16_t)*dx | ((uint32_t)(uint16_t)*dy << 16);
    random_state ^= (uint16_t)previous_x | ((uint32_t)(uint16_t)previous_y << 16);
    uint32_t r = next_random();
    int span = (int)(amplitude * 2u + 1u);
    int nx = (int)(r % (uint32_t)span) - (int)amplitude;
    int ny = (int)((r >> 8) % (uint32_t)span) - (int)amplitude;
    unsigned mode = (r >> 16) % 3u;
    if (!nx) nx = (r & 1u) ? 1 : -1;
    if (!ny) ny = (r & 2u) ? 1 : -1;
    if (mode == 0) ny = 0;
    else if (mode == 1) nx = 0;
    if (nx == previous_x && ny == previous_y) {
        if (mode == 1) ny = ny >= (int)amplitude ? -1 : ny + 1;
        else nx = nx >= (int)amplitude ? -1 : nx + 1;
    }
    int32_t mixed_x = (int32_t)*dx + nx;
    int32_t mixed_y = (int32_t)*dy + ny;
    if (mixed_x > 32767) mixed_x = 32767;
    if (mixed_x < -32768) mixed_x = -32768;
    if (mixed_y > 32767) mixed_y = 32767;
    if (mixed_y < -32768) mixed_y = -32768;
    *dx = (int16_t)mixed_x;
    *dy = (int16_t)mixed_y;
    previous_x = (int16_t)nx;
    previous_y = (int16_t)ny;
    ++sequence;
}
