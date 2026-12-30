#include "pattern_library.h"
#include "stream.h"
#include "noise.h"
#include <math.h>
#include <string.h>

/* Build a cumulative timeline outside the USB IRQ. The ISR reads one entry even
 * if a HID endpoint has been busy for many milliseconds. No floating point in IRQ. */
typedef struct { int32_t x, y; } position;
typedef struct {
    pattern_config cfg;
    uint32_t last, stride, steps;
    position samples[STREAM_CAPACITY];
} plan;

static pattern_point points[PATTERN_MAX_POINTS];
static plan plans[2];
static plan *volatile active;
static plan *prepared;
static struct {
    uint32_t start;
    position sent;
    uint8_t buttons, delay;
    bool firing, wait_release;
} play;

void pattern_init(void)
{
    active = prepared = NULL;
    memset(&play, 0, sizeof play);
    pattern_library_init();
}

static double fov_scale(uint32_t fov_milli)
{
    const double pi = 3.14159265358979323846;
    double fov = fov_milli / 1000.0;
    if (fov <= 60.0) return 0.9;
    if (fov >= 90.0) return 1.0;
    double low = 1.0 / tan(30.0 * pi / 180.0);
    double focal = 1.0 / tan(fov * pi / 360.0);
    return 1.0 - 0.1 * (focal - 1.0) / (low - 1.0);
}

static double axis_scale(const pattern_config *c, uint32_t axis, uint32_t trim, double fov)
{
    double ads = c->mode == 0 ? c->ads_milli / 1000.0 : 50.0;
    double unit = c->multiplier_e8 / 100000000.0;
    double scale = 0.2 * (0.02 / unit) * (50.0 / ads) * (50.0 / (axis / 1000.0)) * fov;
    /* V8.0: DPI is metadata. Only an explicit nonzero reference requests compensation. */
    if (c->reference_dpi) scale *= (double)c->reference_dpi / c->dpi;
    return scale * (trim / 100.0);
}

static int rounded_step(double x)
{
    if (x >= 127) return 127;
    if (x <= -127) return -127;
    int whole = (int)x;
    double fraction = x - whole;
    return whole + (fraction >= 0.5) - (fraction <= -0.5);
}

static bool valid(const pattern_config *c)
{
    return c && c->mode <= 1 && c->dpi >= 100 && c->dpi <= 32000 &&
        c->yaw_milli >= 10 && c->yaw_milli <= 1000000 &&
        c->pitch_milli >= 10 && c->pitch_milli <= 1000000 &&
        c->ads_milli >= 10 && c->ads_milli <= 1000000 &&
        c->multiplier_e8 >= 100000 && c->multiplier_e8 <= 100000000 &&
        c->fov_milli >= 60000 && c->fov_milli <= 90000 &&
        c->trim_x >= 10 && c->trim_x <= 400 && c->trim_y >= 10 && c->trim_y <= 400 &&
        (!c->reference_dpi || (c->reference_dpi >= 100 && c->reference_dpi <= 32000));
}

const char *pattern_prepare(const pattern_config *cfg)
{
    prepared = NULL;
    if (!valid(cfg)) return "RANGE";
    if (!pattern_count()) return "LIBRARY";
    if (cfg->id >= pattern_count()) return "ID";
    plan *current = active;
    if (current && !memcmp(&current->cfg, cfg, sizeof *cfg)) {
        prepared = current;
        return NULL;
    }
    uint32_t n = pattern_decode(cfg->id, points, PATTERN_MAX_POINTS);
    if (!n) return "DATA";
    double duration = points[n - 1].t;
    if (duration <= 0.0) return "EMPTY";
    plan *dst = current == &plans[0] ? &plans[1] : &plans[0];
    double fov = fov_scale(cfg->fov_milli);
    double sx = axis_scale(cfg, cfg->yaw_milli, cfg->trim_x, fov);
    double sy = axis_scale(cfg, cfg->pitch_milli, cfg->trim_y, fov);
    uint32_t total = (uint32_t)duration;
    if (total < duration) ++total;
    dst->stride = (total + STREAM_CAPACITY - 2u) / (STREAM_CAPACITY - 1u);
    dst->last = total / dst->stride;
    if (dst->last >= STREAM_CAPACITY) return "CAPACITY";
    dst->cfg = *cfg;
    dst->steps = 0;
    dst->samples[0] = (position){0, 0};
    uint32_t hi = 1;
    position emitted = {0, 0};
    for (uint32_t j = 1; j <= dst->last; ++j) {
        double t = j * dst->stride;
        double x, y;
        if (t >= duration) {
            x = points[n - 1].x;
            y = points[n - 1].y;
        } else {
            while (hi < n - 1 && points[hi].t <= t) ++hi;
            const pattern_point *a = &points[hi - 1], *b = &points[hi];
            double k = (t - a->t) / (b->t - a->t);
            x = a->x + (b->x - a->x) * k;
            y = a->y + (b->y - a->y) * k;
        }
        int dx = rounded_step(x * sx - emitted.x);
        int dy = rounded_step(y * sy - emitted.y);
        if (dx || dy) ++dst->steps;
        emitted.x += dx;
        emitted.y += dy;
        dst->samples[j] = emitted;
    }
    if (!dst->steps) return "EMPTY";
    prepared = dst;
    return NULL;
}

void pattern_commit(void)
{
    if (!prepared || prepared == active) return;
    play.firing = false;
    active = prepared;
}

void pattern_stop(void)
{
    active = NULL;
    play.firing = false;
}

bool pattern_selected(void) { return active != NULL; }

void pattern_snapshot(pattern_status *out)
{
    const plan *p = active;
    if (p) {
        out->config = p->cfg;
        out->steps = p->steps;
        out->firing = play.firing;
    } else {
        memset(out, 0, sizeof *out);
        out->config.id = PATTERN_NONE;
    }
}

void pattern_reset_buttons(void)
{
    if (play.buttons & 1u) play.wait_release = true;
    play.buttons = 0;
    play.firing = false;
}

void pattern_buttons(uint8_t buttons, uint32_t now)
{
    uint8_t previous = play.buttons;
    play.buttons = buttons;
    if (!(buttons & 1u)) {
        play.wait_release = false;
        play.firing = false;
        return;
    }
    const plan *p = active;
    if (!p || play.wait_release) return;
    if (!p->cfg.mode && !(buttons & 2u)) {
        play.firing = false;
        return;
    }
    if (!(previous & 1u) && (p->cfg.mode || (previous & 2u))) {
        play.start = now;
        play.delay = noise_trigger_ms();
        play.sent = (position){0, 0};
        play.firing = true;
    }
}

static int16_t limit(int32_t v) { return (int16_t)(v < -127 ? -127 : v > 127 ? 127 : v); }

bool pattern_take(uint32_t now, int16_t *dx, int16_t *dy)
{
    const plan *p = active;
    if (!p || !play.firing) return false;
    uint32_t elapsed = now - play.start;
    if (elapsed < play.delay) return false;
    uint32_t slot = (elapsed - play.delay) / p->stride;
    if (slot > p->last) slot = p->last;
    position target = p->samples[slot];
    *dx = limit(target.x - play.sent.x);
    *dy = limit(target.y - play.sent.y);
    play.sent.x += *dx;
    play.sent.y += *dy;
    if (slot == p->last && play.sent.x == target.x && play.sent.y == target.y) play.firing = false;
    return *dx || *dy;
}
