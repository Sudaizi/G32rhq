#include "control.h"
#include "click.h"
#include "stream.h"
#include "noise.h"
#include "pattern.h"
#include "preferences.h"
#include <stdio.h>
#include <string.h>
#ifdef GD32H73X_75X
#include "board.h"
#include "bridge.h"
#include "fusion_net.h"
#endif

enum { SESSION_MS = 3500, MOVE_MS = 15 };
typedef struct { uint32_t ip; uint16_t port; } peer;
/* V8.0 的画面比例可以和像素宽高比不同，按上位机选择原样保存。 */
typedef struct { uint16_t width, height, aspect_w, aspect_h; } display_config;
static struct {
    char uuid[37];
    peer src, owner;
    display_config display;
    uint32_t last, seq, received, stream_received, generation;
    uint8_t button_layout;
    int16_t dx, dy;
    bool attached, enabled, owned, pending, stream_waiting;
} s;

void control_init(const uint32_t uid[3])
{
    memset(&s, 0, sizeof s);
    stream_reset();
    noise_init(uid);
    pattern_init();
    uint32_t seed = uid[0] ^ (uid[1] << 11) ^ (uid[2] >> 5);
#ifdef GD32H73X_75X
    seed ^= DWT->CYCCNT;
#endif
    click_init(seed);
    /* UUIDv8，版本与变体在固定字段中，保留全部 96 位芯片 UID。 */
    snprintf(s.uuid, sizeof s.uuid, "%08lx-%04lx-8759-8000-%04lx%08lx",
             (unsigned long)uid[0], (unsigned long)(uid[1] >> 16),
             (unsigned long)(uid[1] & 65535u), (unsigned long)uid[2]);
}

const char *control_uuid(void) { return s.uuid; }
void control_peer(uint32_t ip, uint16_t port) { s.src = (peer){ip, port}; }

static void stop(void)
{
    ++s.generation;
    pattern_stop();
    click_configure(NULL);
    s.display = (display_config){0};
    s.enabled = false;
    s.pending = false;
    s.stream_waiting = false;
    s.stream_received = 0;
    stream_flush();
    noise_reset();
}

static bool local_active(void)
{
    return pattern_selected() || click_enabled();
}

static void set_click(const click_config *config)
{
    if (click_configure(config)) pattern_reset_buttons();
}

static uint32_t enter(uint32_t *now)
{
#ifdef GD32H73X_75X
    uint32_t mask = __get_PRIMASK();
    __disable_irq();
    *now = board_millis();
    return mask;
#else
    (void)now;
    return 0;
#endif
}

static void leave(uint32_t mask)
{
#ifdef GD32H73X_75X
    __set_PRIMASK(mask);
#else
    (void)mask;
#endif
}

void control_link_down(void)
{
    uint32_t now, mask = enter(&now);
    stop();
    s.owned = false;
    leave(mask);
}

void control_button_layout(uint8_t mask) { s.button_layout = mask; }

void control_mouse(bool attached)
{
    if (!attached) {
        stop();
        pattern_reset_buttons();
    }
    s.attached = attached;
    s.pending = false;
    s.stream_waiting = false;
    s.stream_received = 0;
}

void control_tick(uint32_t now)
{
    if (s.owned && now - s.last >= (local_active() ? PATTERN_SESSION_MS : SESSION_MS)) {
        stop();
        s.owned = false;
    }
    if (click_expire(now)) pattern_reset_buttons();
    if (s.pending && now - s.received >= MOVE_MS) s.pending = false;
}

/* 在 USB 中断/1 ms 补帧路径内消费。最新 MOVE 优先，随后按时间戳取出数据融合队列。 */
bool control_take(uint32_t now, int16_t *dx, int16_t *dy)
{
    if (!dx || !dy) return false;
    if (pattern_selected()) {
        control_tick(now);
        return s.attached && s.enabled && pattern_take(now, dx, dy);
    }
    int32_t x = 0, y = 0;
    bool have = false;
    /* Capture a MOVE that reaches its trigger edge before session expiry
     * clears the control state. */
    if (s.pending && now - s.received >= noise_trigger_ms() &&
        now - s.received < MOVE_MS) {
        x = s.dx;
        y = s.dy;
        s.pending = false;
        have = (x || y);
    }
    control_tick(now);
    int16_t sx = 0, sy = 0;
    if (s.enabled) {
        if (s.stream_waiting && now - s.stream_received >= noise_trigger_ms()) {
            stream_discard_before(noise_trigger_ms());
            s.stream_waiting = false;
        }
        if (!s.stream_waiting && stream_tick(now, &sx, &sy)) {
            x += sx;
            y += sy;
            have = have || sx || sy;
        }
    }
    if (!have) return false;
    *dx = (int16_t)(x > 32767 ? 32767 : x < -32768 ? -32768 : x);
    *dy = (int16_t)(y > 32767 ? 32767 : y < -32768 ? -32768 : y);
    return true;
}

static bool decimal(const char **p, uint32_t *out)
{
    const char *q = *p;
    uint32_t x = 0;
    if (*q < '0' || *q > '9') return false;
    while (*q >= '0' && *q <= '9') {
        uint32_t d = (uint32_t)(*q++ - '0');
        if (x > (UINT32_MAX - d) / 10u) return false;
        x = x * 10u + d;
    }
    *p = q;
    *out = x;
    return true;
}

static bool delta(const char **p, int16_t *out)
{
    if (**p != ' ') return false;
    ++*p;
    bool neg = **p == '-';
    if (neg) ++*p;
    uint32_t value;
    if (!decimal(p, &value) || value > 127u) return false;
    *out = neg ? -(int16_t)value : (int16_t)value;
    return true;
}

static bool ticks(const char **p, uint16_t *out)
{
    if (**p != ' ') return false;
    ++*p;
    uint32_t value;
    if (!decimal(p, &value) || value > 65535u) return false;
    *out = (uint16_t)value;
    return true;
}

/* Accept only locale-independent, exactly representable decimal fields. */
static bool field(const char **p, unsigned digits, uint32_t *out)
{
    uint32_t value;
    if (**p != ' ') return false;
    ++*p;
    if (!decimal(p, &value)) return false;
    bool fraction = digits && **p == '.';
    if (fraction) {
        ++*p;
        if (**p < '0' || **p > '9') return false;
    }
    while (digits--) {
        uint32_t d = 0;
        if (fraction && **p >= '0' && **p <= '9') d = (uint32_t)(*(*p)++ - '0');
        if (value > (UINT32_MAX - d) / 10u) return false;
        value = value * 10u + d;
    }
    *out = value;
    return !**p || **p == ' ';
}

static bool parse_click(const char *p, click_config *c)
{
    return field(&p, 0, &c->rpm) && field(&p, 0, &c->hold_ms) &&
           (!*p || (field(&p, 0, &c->limit_ms) && !*p));
}

static const char *parse_display(const char *p, display_config *config)
{
    uint32_t w, h, a, b;
    if (*p++ != ' ' || !decimal(&p, &w) || (*p != 'x' && *p != 'X' && *p != '*'))
        return "FORMAT";
    ++p;
    if (!decimal(&p, &h) || *p++ != ' ' || !decimal(&p, &a) ||
        *p++ != ':' || !decimal(&p, &b) || *p) return "FORMAT";
    if (!w || !h || !a || !b || w > UINT16_MAX || h > UINT16_MAX ||
        a > UINT16_MAX || b > UINT16_MAX) return "RANGE";
    *config = (display_config){(uint16_t)w, (uint16_t)h, (uint16_t)a, (uint16_t)b};
    return NULL;
}

/* A dash preserves the live value, including changes made with a physical key. */
typedef struct {
    uint32_t ratio, delay;
    bool keep_ratio, keep_delay;
} tune_request;

static bool tune_field(const char **p, uint32_t *value, bool *keep)
{
    if (**p != ' ') return false;
    ++*p;
    *keep = **p == '-';
    if (!*keep) return decimal(p, value);
    ++*p;
    return true;
}

static bool parse_tune(const char *p, tune_request *request)
{
    return tune_field(&p, &request->ratio, &request->keep_ratio) &&
           tune_field(&p, &request->delay, &request->keep_delay) && !*p &&
           !(request->keep_ratio && request->keep_delay);
}

static const char *apply_tune(const tune_request *request, uint32_t now)
{
    noise_config current;
    noise_get_config(&current);
    uint32_t ratio = request->keep_ratio ? current.ratio : request->ratio;
    uint32_t delay = request->keep_delay ? current.trigger_ms : request->delay;
    if (ratio == current.ratio && delay == current.trigger_ms) return NULL;
    if (!noise_set_config(ratio, delay)) return "RANGE";
    preferences_changed(now); /* Schedule only. Flash is written by the foreground loop. */
    return NULL;
}

static bool track_config(const char *p, pattern_config *c, uint32_t *version)
{
    *c = (pattern_config){0, 0, 800, 50000, 50000, 50000, 2000000, 84000, 100, 100, 0};
    if (!field(&p, 0, &c->id)) return false;
    if (strlen(p) != 9 &&
        !(field(&p, 0, &c->mode) && field(&p, 0, &c->dpi) &&
          field(&p, 3, &c->yaw_milli) && field(&p, 3, &c->pitch_milli) &&
          field(&p, 3, &c->ads_milli) && field(&p, 8, &c->multiplier_e8) &&
          field(&p, 3, &c->fov_milli) && field(&p, 0, &c->trim_x) &&
          field(&p, 0, &c->trim_y) && field(&p, 0, &c->reference_dpi))) return false;
    if (*p++ != ' ') return false;
    uint32_t hex = 0;
    for (int i = 0; i < 8; ++i) {
        char ch = *p++;
        hex <<= 4;
        if ('0' <= ch && ch <= '9') hex |= ch - '0';
        else if ('a' <= ch && ch <= 'f') hex |= ch - 'a' + 10;
        else if ('A' <= ch && ch <= 'F') hex |= ch - 'A' + 10;
        else return false;
    }
    *version = hex;
    return !*p;
}

size_t control_handle(const uint8_t *src, size_t len, uint8_t *dst, size_t cap, uint32_t now)
{
    char buf[1472];
    stream_step steps[STREAM_BATCH_MAX];
    unsigned nsteps = 0;
    if (!src || len < 8 || len >= sizeof buf || memchr(src, 0, len) || memcmp(src, "F2 ", 3)) return 0;
    memcpy(buf, src, len);
    buf[len] = 0;
    const char *p = buf + 3;
    uint32_t seq;
    if (!decimal(&p, &seq) || *p++ != ' ') return 0;
#ifdef GD32H73X_75X
    /* 诊断不占用控制会话，也不修改心跳时间、序号及设备配置。 */
    if (!strcmp(p, "NET GET")) return fusion_net_report(seq, dst, cap);
#endif
    bool move = !strncmp(p, "MOVE", 4);
    bool get = !strcmp(p, "GET"), halt = !strcmp(p, "STOP"), arm = !strcmp(p, "ARM");
    bool flush = !strcmp(p, "STREAM FLUSH");
    bool queue = !flush && !strncmp(p, "STREAM ", 7);
    bool query = !strcmp(p, "TRACK GET");
    bool select = !strncmp(p, "TRACK SET ", 10);
    bool click_set = !strncmp(p, "CLICK SET", 9) && (!p[9] || p[9] == ' ');
    bool click_off = !strcmp(p, "CLICK OFF");
    bool click_timing = !strcmp(p, "CLICK TIMING");
    bool click = click_set || click_off || click_timing || !strcmp(p, "CLICK GET");
    /* 组合帧沿用 TRACK 的 mode，整帧校验后才提交两项。 */
    char *suffix = select ? strstr(p + 10, " CLICK") : NULL;
    if (suffix) *suffix = 0;
    click_config repeat = {0};
    click_status clicks;
    bool info = !strncmp(p, "TRACK INFO ", 11);
    bool display_get = !strcmp(p, "DISPLAY GET");
    bool display_set = !strncmp(p, "DISPLAY SET", 11) && (!p[11] || p[11] == ' ');
    bool display = display_get || display_set || !strcmp(p, "DISPLAY CLEAR");
    display_config screen = {0};
    const char *display_error = display_set ? parse_display(p + 11, &screen) : NULL;
    bool tune_set = !strncmp(p, "TUNE SET", 8) && (!p[8] || p[8] == ' ');
    bool tune = tune_set || !strcmp(p, "TUNE GET");
    bool report = query || select || tune;
    tune_request adjustment;
    pattern_config cfg;
    uint32_t version = 0, id = 0;
    bool parsed = !select || track_config(p + 9, &cfg, &version);
    if (suffix) {
        repeat.mode = cfg.mode;
        parsed = parsed && parse_click(suffix + 6, &repeat);
    } else if (click_set) {
        p += 9;
        parsed = field(&p, 0, &repeat.mode) && parse_click(p, &repeat);
    }
    if (tune_set) parsed = parse_tune(p + 8, &adjustment);
    if (info) {
        p += 10;
        parsed = field(&p, 0, &id) && !*p;
    }
    int16_t dx = 0, dy = 0;
    if (move) {
        p += 4;
        if (!delta(&p, &dx) || !delta(&p, &dy) || *p) return 0;
    } else if (queue) {
        p += 6;
        do {
            if (nsteps == STREAM_BATCH_MAX || !ticks(&p, &steps[nsteps].t) ||
                !delta(&p, &steps[nsteps].dx) || !delta(&p, &steps[nsteps].dy))
                return 0;
            ++nsteps;
        } while (*p);
    }
    const char *err = NULL;
    pattern_status state;
    pattern_info entry;
    noise_config noise;
    unsigned vid = 0, pid = 0, host = 0, pc = 0, last = 0, peak = 0;
    /* 只保护共享状态提交和快照，解析和格式化时 USB IRQ 可抢占。 */
    uint32_t mask = enter(&now);
    control_tick(now);
    bool same = s.owned && s.src.ip == s.owner.ip && s.src.port == s.owner.port;
    bool fresh = !same || (int32_t)(seq - s.seq) > 0;
    if (move) {
        if (same && fresh && !local_active()) {
            s.seq = seq;
            s.pending = s.attached && s.enabled && (dx || dy);
            s.dx = dx;
            s.dy = dy;
            s.received = now;
#ifdef GD32H73X_75X
            /* 唤醒 USB 调度，鼠标静止时也可立即交付这一笔增量。 */
            if (s.pending) NVIC_SetPendingIRQ(USBHS0_IRQn);
#endif
        }
        leave(mask);
        return 0;
    }
    if (queue) {
        if (same && fresh && !local_active()) {
            s.seq = seq;
            s.last = now;
            if (s.enabled) {
                /* 时间戳从 0 开始，或队列已空时，开始新的延迟事件。 */
                if (steps[0].t == 0 || !stream_pending()) {
                    stream_flush();
                    s.stream_received = now;
                    s.stream_waiting = true;
                }
                for (unsigned i = 0; i < nsteps; ++i)
                    if (!stream_append(now, steps[i].t, steps[i].dx, steps[i].dy)) break;
            }
#ifdef GD32H73X_75X
            /* 鼠标静止时立即拉起第一拍融合位移。 */
            if (s.enabled) NVIC_SetPendingIRQ(USBHS0_IRQn);
#endif
        }
        leave(mask);
        return 0;
    }
    if (halt) {
        stop();
        if (same && fresh) s.seq = seq;
        else if (!same) s.owned = false;
    } else if (click) {
        if (!same) err = "SESSION";
        else if (!fresh) err = "STALE";
        else {
            s.seq = seq;
            if (click_set) {
                uint8_t required = repeat.mode ? 1u : 3u;
                if (!parsed) err = "FORMAT";
                else if (!click_valid(&repeat)) err = "RANGE";
                else if (s.enabled && !pattern_selected()) err = "BUSY";
                else if (!s.attached) err = "MOUSE";
                else if ((s.button_layout & required) != required) err = "BUTTONS";
                else if (pattern_selected()) {
                    pattern_snapshot(&state);
                    if (state.config.mode != repeat.mode) err = "MODE";
                }
                set_click(err ? NULL : &repeat);
                if (!err) s.last = now;
            } else if (click_off) set_click(NULL);
            if (!err) click_snapshot(&clicks);
        }
    } else if (display || tune) {
        /* 参数读写不续期、不触发或重启轨迹。只有抖动率和开始时机持久化。 */
        if (!same) err = "SESSION";
        else if (!fresh) err = "STALE";
        else {
            s.seq = seq;
            if (tune_set) err = parsed ? apply_tune(&adjustment, now) : "FORMAT";
            else if (display) {
                if (display_error) err = display_error;
                else if (display_get) screen = s.display;
                else s.display = screen;
            }
        }
    } else if (info) {
        if (!parsed) err = "FORMAT";
        else if (!pattern_lookup(id, &entry)) err = "ID";
    } else if (select) {
        if (!same) err = "SESSION";
        else if (!fresh) err = "STALE";
        else if (s.enabled && !pattern_selected()) err = "BUSY";
        else {
            s.seq = seq;
            uint32_t generation = s.generation;
            uint8_t required = cfg.mode ? 1u : 3u;
            if (!parsed) err = "FORMAT";
            else if (suffix && !click_valid(&repeat)) err = "RANGE";
            else if (!pattern_count()) err = "LIBRARY";
            else if (version != pattern_version()) err = "VERSION";
            else if (!s.attached) err = "MOUSE";
            else if ((s.button_layout & required) != required) err = "BUTTONS";
            else {
                leave(mask);
                err = pattern_prepare(&cfg);
                mask = enter(&now);
                control_tick(now);
                if (!s.attached) err = "MOUSE";
                else if (!s.owned || generation != s.generation || s.seq != seq) err = "SESSION";
            }
            if (err) {
                if (local_active()) stop();
            } else {
                if (click_enabled()) {
                    pattern_snapshot(&state);
                    if (memcmp(&state.config, &cfg, sizeof cfg)) set_click(NULL);
                }
                pattern_commit();
                /* 不带 CLICK 后缀的旧版选轨帧始终关闭连点，避免跨配置继承。 */
                set_click(suffix ? &repeat : NULL);
                s.enabled = true;
                s.last = now;
                s.pending = s.stream_waiting = false;
                stream_flush();
            }
        }
    } else if (get || query) {
        if (!same && (s.enabled || click_enabled())) err = "BUSY";
        else if (query && !fresh) err = "STALE";
        else if (fresh) {
            if (!same) s.display = (display_config){0};
            s.owner = s.src;
            s.owned = true;
            s.seq = seq;
            if (query || !local_active()) s.last = now;
        }
    } else if (arm) {
        if (!same) err = "SESSION";
        else if (!fresh) err = "STALE";
        else if (local_active()) err = "BUSY";
        else if (!s.attached) {
            s.seq = seq;
            err = "MOUSE";
        }
        else {
            s.enabled = true;
            s.pending = false;
            stream_flush();
            s.stream_waiting = false;
            s.stream_received = 0;
            noise_reset();
            s.seq = seq;
            s.last = now;
        }
    } else if (flush) {
        if (!same) err = "SESSION";
        else if (!fresh) err = "STALE";
        else if (local_active()) err = "BUSY";
        else {
            stream_flush();
            s.stream_waiting = false;
            s.stream_received = 0;
            s.seq = seq;
            s.last = now;
        }
    } else err = "COMMAND";
    unsigned enabled = s.enabled, attached = s.attached;
    uint8_t save_state = 0;
    if (!err && report) {
        pattern_snapshot(&state);
        noise_get_config(&noise);
        save_state = preferences_state();
    }
#ifdef GD32H73X_75X
    vid = fusion_usb_diag.vid;
    pid = fusion_usb_diag.pid;
    host = fusion_usb_diag.usb1_mbps;
    pc = fusion_usb_diag.usb5_mbps;
    last = fusion_usb_diag.last_cycles;
    peak = fusion_usb_diag.max_cycles;
#endif
    leave(mask);
    if (!dst || cap == 0) return 0;
    int n;
    if (err) n = snprintf((char *)dst, cap, "F2 %lu ERR %s", (unsigned long)seq, err);
    else if (click_timing) {
        n = snprintf((char *)dst, cap, "F2 %lu TIMING %lu %lu %lu", (unsigned long)seq,
                     (unsigned long)clicks.min_ms, (unsigned long)clicks.max_ms,
                     (unsigned long)clicks.last_ms);
    } else if (click) {
        const click_config *c = &clicks.config;
        n = snprintf((char *)dst, cap, "F2 %lu CLICK %u %u %u %u %u %u %u %lu",
                     (unsigned long)seq, (unsigned)(c->rpm != 0), (unsigned)c->mode,
                     (unsigned)c->rpm, (unsigned)c->hold_ms, (unsigned)c->limit_ms,
                     (unsigned)clicks.active, (unsigned)clicks.down, (unsigned long)clicks.count);
    } else if (display) {
        if (screen.width)
            n = snprintf((char *)dst, cap, "F2 %lu DISPLAY %ux%u %u:%u", (unsigned long)seq,
                         (unsigned)screen.width, (unsigned)screen.height,
                         (unsigned)screen.aspect_w, (unsigned)screen.aspect_h);
        else n = snprintf((char *)dst, cap, "F2 %lu DISPLAY NONE", (unsigned long)seq);
    } else if (info)
        n = snprintf((char *)dst, cap, "F2 %lu INFO %u %u %08X %s", (unsigned long)seq,
                     (unsigned)id, (unsigned)entry.points, (unsigned)entry.crc, entry.path);
    else n = snprintf((char *)dst, cap, "F2 %lu OK %s %u %u %u %u %u %u %u %u",
                      (unsigned long)seq, s.uuid, enabled, attached, vid, pid, host, pc, last, peak);
    if (!err && report && n > 0 && (size_t)n < cap) {
        const pattern_config *c = &state.config;
        int extra = snprintf((char *)dst + n, cap - n,
            " TRACK %u %08X %u %u %u %u %u %u %u %u %u %u %u %u %u %u %u %u",
            (unsigned)pattern_count(), (unsigned)pattern_version(), (unsigned)c->id, (unsigned)c->mode,
            (unsigned)c->dpi, (unsigned)c->yaw_milli, (unsigned)c->pitch_milli, (unsigned)c->ads_milli,
            (unsigned)c->multiplier_e8, (unsigned)c->fov_milli, (unsigned)c->trim_x,
            (unsigned)c->trim_y, (unsigned)c->reference_dpi, (unsigned)state.steps,
            (unsigned)state.firing, (unsigned)noise.ratio, (unsigned)noise.trigger_ms,
            (unsigned)save_state);
        if (extra <= 0) return 0;
        n += extra;
    }
    return n > 0 && (size_t)n < cap ? (size_t)n : 0;
}
