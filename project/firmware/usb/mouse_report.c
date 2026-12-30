#include "mouse_report.h"
#include "control.h"
#include "click.h"
#include "noise.h"
#include "pattern.h"
#include <string.h>

/* USB HID 1.11 §6.2.2。仅对 Mouse 应用集合中能确定布局的报告做修改。
 * 支持的输入报告上限包含 Report ID。超限或未识别时退回原样转发。 */
#define MAX_BYTES 64u
#define MAX_IDS 8u
#define MAX_USAGES 32u
#define MAX_PUSH 4u

typedef struct {
    uint32_t page, width, count;
    int32_t minimum, maximum;
    uint8_t id;
} globals;

typedef struct {
    uint32_t first, last;
} usage_range;

typedef struct {
    usage_range ranges[MAX_USAGES];
    unsigned count;
    bool open;
} locals;

typedef struct {
    unsigned bit, width;
    int32_t minimum, maximum;
} axis;

typedef struct {
    unsigned bits;
    unsigned left, right; /* 一起保存 Report ID 偏移，位号加 1，零表示缺失。 */
    axis x, y;
    uint8_t id, relative[MAX_BYTES];
} report;

static report inputs[MAX_IDS];
static report *mouse;
static uint8_t held[MAX_BYTES];
static size_t held_len;
static bool sync_buttons, sent_left;

static uint32_t usage(const locals *l, unsigned index)
{
    for (unsigned i = 0; i < l->count; ++i) {
        const usage_range *r = &l->ranges[i];
        if (index <= r->last - r->first) return r->first + index;
        index -= r->last - r->first + 1u;
    }
    return 0;
}

static int32_t signed_item(uint32_t raw, unsigned size)
{
    if (size == 1) return (int8_t)raw;
    if (size == 2) return (int16_t)raw;
    return (int32_t)raw;
}

static bool input_fields(const globals *g, const locals *l, uint32_t flags, bool in_mouse)
{
    report *r = inputs;
    while (r < inputs + MAX_IDS && r->bits && r->id != g->id) ++r;
    if (r == inputs + MAX_IDS) return false;
    if (!r->bits) {
        r->id = g->id;
        r->bits = g->id ? 8u : 0u;
    }
    /* 先验证剩余位数，再乘 Report Size 与 Report Count。 */
    if (!g->width || !g->count || g->count > (8u * MAX_BYTES - r->bits) / g->width)
        return false;
    unsigned start = r->bits;
    r->bits += g->count * g->width;
    if (flags & 1u) return true; /* Constant 同样占位 */
    bool relative = (flags & 4u) != 0;
    if (relative) {
        /* 合成静止帧时清掉所有相对字段，包括滚轮、横滚和额外位移。 */
        for (unsigned bit = start; bit < r->bits; ++bit)
            r->relative[bit / 8] |= (uint8_t)(1u << (bit % 8));
    }
    if (in_mouse && !relative && (flags & 2u) && g->width == 1) {
        for (unsigned i = 0; i < g->count; ++i) {
            uint32_t u = usage(l, i);
            if (u == 0x90001u) r->left = start + i + 1;
            if (u == 0x90002u) r->right = start + i + 1;
        }
    }
    /* 位移只识别相对 X/Y。 */
    if (!in_mouse || !relative || !(flags & 2u)) return true;
    if (g->width != 8 && g->width != 12 && g->width != 16) return true;
    int32_t sign = 1 << (g->width - 1);
    if (g->minimum >= 0 || g->maximum <= 0 || g->minimum < -sign || g->maximum >= sign)
        return true;
    for (unsigned i = 0; i < g->count; ++i) {
        uint32_t u = usage(l, i);
        if (u != 0x10030 && u != 0x10031) continue;
        axis *a = u == 0x10030 ? &r->x : &r->y;
        if (a->width) return false;
        *a = (axis){start + i * g->width, g->width, g->minimum, g->maximum};
    }
    return true;
}

void mouse_reset(void)
{
    pattern_reset_buttons();
    click_reset();
    sent_left = false;
    held_len = 0;
    sync_buttons = false;
    memset(held, 0, sizeof held);
    noise_reset();
}

bool mouse_parse(const uint8_t *descriptor, size_t len)
{
    globals g = {0}, stack[MAX_PUSH];
    locals l = {0};
    unsigned sp = 0, depth = 0, mouse_depth = 0;
    bool numbered = false;
    mouse = NULL;
    control_button_layout(0);
    mouse_reset();
    memset(inputs, 0, sizeof inputs);
    if (!descriptor) return false;
    for (size_t pos = 0; pos < len;) {
        uint8_t prefix = descriptor[pos++];
        unsigned n = prefix & 3u;
        if (n == 3) n = 4;
        if (prefix == 0xFE || n > len - pos) return false;
        uint32_t value = 0;
        for (unsigned i = 0; i < n; ++i) value |= (uint32_t)descriptor[pos++] << (8 * i);

        switch (prefix & 0xFCu) {
        case 0x04: g.page = value; break;
        case 0x14: g.minimum = signed_item(value, n); break;
        case 0x24: g.maximum = signed_item(value, n); break;
        case 0x74: g.width = value; break;
        case 0x94: g.count = value; break;
        case 0x84:
            if (n != 1 || !value) return false;
            numbered = true;
            g.id = (uint8_t)value;
            break;
        case 0xA4:
            if (sp == MAX_PUSH) return false;
            stack[sp++] = g;
            break;
        case 0xB4:
            if (!sp) return false;
            g = stack[--sp];
            break;
        case 0x08: /* Usage */
        case 0x18: /* Usage Minimum */
            if (l.open || l.count == MAX_USAGES) return false;
            if (n != 4) value |= g.page << 16;
            l.ranges[l.count++] = (usage_range){value, value};
            l.open = (prefix & 0x10u) != 0;
            break;
        case 0x28: { /* Usage Maximum */
            if (!l.open) return false;
            if (n != 4) value |= g.page << 16;
            usage_range *r = &l.ranges[l.count - 1];
            if (value < r->first || (value >> 16) != (r->first >> 16)) return false;
            r->last = value;
            l.open = false;
            break;
        }
        case 0xA0: /* Collection */
            ++depth;
            if (value == 1 && usage(&l, 0) == 0x10002) mouse_depth = depth;
            break;
        case 0xC0: /* End Collection */
            if (!depth || n) return false;
            if (depth == mouse_depth) mouse_depth = 0;
            --depth;
            break;
        case 0x80:
            if (!n || !depth || !input_fields(&g, &l, value, mouse_depth != 0)) return false;
            break;
        case 0x90: /* Output、Feature 各自计数，不占 Input 的位偏移。 */
        case 0xB0:
            break;
        case 0xA8: /* Delimiter 的多套用途不参与补偿。 */
            return false;
        default:
            if ((prefix & 0x0Cu) == 0 || (prefix & 0x0Cu) == 12) return false;
            break;
        }
        if (!(prefix & 0x0Cu)) {
            if (l.open) return false;
            l.count = 0; /* 任意 Main 项都会重置 Local 项。 */
        }
    }
    if (depth || sp || l.count) return false;
    report *selected = NULL;
    for (unsigned i = 0; i < MAX_IDS && inputs[i].bits; ++i) {
        report *r = &inputs[i];
        if (numbered && !r->id) return false;
        if (!selected && r->x.width && r->y.width) selected = r;
    }
    mouse = selected;
    if (mouse) control_button_layout((mouse->left ? 1u : 0u) | (mouse->right ? 2u : 0u));
    return mouse != NULL;
}

/* HID 相对量是低位在前的补码，各轴独立饱和。一个字段最多跨三字节。 */
static void add_axis(uint8_t *p, const axis *a, int16_t delta)
{
    if (!delta) return;
    p += a->bit / 8u;
    unsigned shift = a->bit % 8u;
    unsigned bytes = (shift + a->width + 7u) / 8u;
    uint32_t mask = (1u << a->width) - 1u;
    uint32_t word = 0;
    for (unsigned i = 0; i < bytes; ++i) word |= (uint32_t)p[i] << (8u * i);
    int32_t value = (int32_t)((word >> shift) & mask);
    if (value & (1 << (a->width - 1u))) value -= 1 << a->width;
    value += delta;
    if (value > a->maximum) value = a->maximum;
    if (value < a->minimum) value = a->minimum;
    word = (word & ~(mask << shift)) | (((uint32_t)value & mask) << shift);
    for (unsigned i = 0; i < bytes; ++i) p[i] = (uint8_t)(word >> (8u * i));
}

static bool is_mouse_report(const uint8_t *data, size_t len)
{
    if (!mouse || !data || !len || (mouse->id && data[0] != mouse->id)) return false;
    size_t bytes = (mouse->bits + 7u) / 8u;
    if (len < bytes || len > MAX_BYTES) {
        if (click_captured()) {
            /* 截断包不能充当松手。保留上个完整模板，补一次有效的抬起报告。 */
            click_configure(NULL);
            pattern_reset_buttons();
            noise_reset();
            sync_buttons = held_len != 0;
        } else mouse_reset();
        return false;
    }
    return true;
}

static bool pressed(const uint8_t *data, unsigned field)
{
    if (!field) return false;
    unsigned bit = field - 1;
    return (data[bit / 8] & (1u << (bit % 8))) != 0;
}

static uint8_t buttons(const uint8_t *data)
{
    return (pressed(data, mouse->left) ? 1u : 0u) |
           (pressed(data, mouse->right) ? 2u : 0u);
}

/* 只覆盖描述符指定的 Button 1，保留 Report ID、其它按键和厂商字段。 */
static void write_left(uint8_t *data, bool down)
{
    if (!mouse->left) return;
    unsigned bit = mouse->left - 1u;
    uint8_t mask = (uint8_t)(1u << (bit % 8));
    if (down) data[bit / 8] |= mask;
    else data[bit / 8] &= (uint8_t)~mask;
    sent_left = down;
}

void mouse_input(uint8_t *data, size_t len, uint32_t now)
{
    if (!is_mouse_report(data, len)) return;
    /* 只从物理报告提取按键边沿。静止补帧与网络数据不触发。 */
    if (click_enabled()) control_tick(now);
    uint8_t raw = buttons(data);
    click_buttons(raw, now);
    pattern_buttons(raw, now);
    /* 普通透传仅快速保存模板。只有确实需要合成报告时才逐字节清相对量。 */
    sync_buttons = false;
    held_len = len;
    memcpy(held, data, len);
    int16_t dx, dy;
    if (control_take(now, &dx, &dy)) {
        noise_apply(&dx, &dy, data, len, now);
        add_axis(data, &mouse->x, dx);
        add_axis(data, &mouse->y, dy);
    }
    bool left = click_output(now);
    if (left != (bool)(raw & 1u)) write_left(data, left);
    else sent_left = left;
}

bool mouse_suspended_input(const uint8_t *data, size_t len)
{
    if (!is_mouse_report(data, len)) return false;
    /* USB5 挂起时 control_mouse(false) 已关闭连点，只记录物理状态。 */
    click_buttons(buttons(data), 0);
    bool activity = false;
    for (size_t i = 0; i < len; ++i) {
        uint8_t rel = mouse->relative[i];
        if (data[i] & rel) activity = true;
        if (held_len != len || ((held[i] ^ data[i]) & (uint8_t)~rel))
            sync_buttons = activity = true;
        held[i] = data[i] & (uint8_t)~rel;
    }
    held_len = len;
    return activity;
}

/* 挂起时如果撤销了端点里尚未交付的鼠标帧，恢复后需同步其中的按键。 */
bool mouse_resync_needed(const uint8_t *data, size_t len)
{
    if (!held_len || !is_mouse_report(data, len)) return false;
    sync_buttons = true;
    return true;
}

static void copy_absolute(uint8_t *dst)
{
    for (size_t i = 0; i < held_len; ++i)
        dst[i] = held[i] & (uint8_t)~mouse->relative[i];
}

size_t mouse_resume(uint8_t *dst, size_t cap)
{
    if ((!sync_buttons && !sent_left) || !held_len || !dst || cap < held_len) return 0;
    bool left = click_level();
    if (!sync_buttons && sent_left == left) return 0;
    sync_buttons = false;
    copy_absolute(dst);
    write_left(dst, left);
    return held_len;
}

size_t mouse_idle(uint8_t *dst, size_t cap, uint32_t now)
{
    if (!dst || !held_len || cap < held_len) return 0;
    int16_t dx, dy;
    bool move = control_take(now, &dx, &dy);
    bool left = click_output(now);
    if (!move && left == sent_left) return 0;
    copy_absolute(dst);
    if (move) {
        noise_apply(&dx, &dy, dst, held_len, now);
        add_axis(dst, &mouse->x, dx);
        add_axis(dst, &mouse->y, dy);
    }
    write_left(dst, left);
    return held_len;
}
