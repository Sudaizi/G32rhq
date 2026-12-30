#include "pattern_library.h"
#include <string.h>

enum { HEADER = 32, RECORD = 16, ARCHIVE_LIMIT = 0x330000 };
static const uint8_t *library;
static uint32_t entries, version;

static uint32_t word(const uint8_t *p)
{
    return p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

uint32_t pattern_crc32(const uint8_t *data, size_t len)
{
    static const uint32_t table[16] = {
        0, 0x1db71064, 0x3b6e20c8, 0x26d930ac, 0x76dc4190, 0x6b6b51f4, 0x4db26158, 0x5005713c,
        0xedb88320, 0xf00f9344, 0xd6d6a3e8, 0xcb61b38c, 0x9b64c2b0, 0x86d3d2d4, 0xa00ae278, 0xbdbdf21c
    };
    uint32_t crc = UINT32_MAX;
    while (len--) {
        crc ^= *data++;
        crc = (crc >> 4) ^ table[crc & 15u];
        crc = (crc >> 4) ^ table[crc & 15u];
    }
    return ~crc;
}

void pattern_library_init(void)
{
#ifdef GD32H73X_75X
    extern const uint8_t pattern_blob[], pattern_blob_end[];
    pattern_mount(pattern_blob, (uintptr_t)pattern_blob_end - (uintptr_t)pattern_blob);
#endif
}

/* CAP1 indexes immutable, independently checksummed records. USB passthrough
 * remains available even with a missing or incomplete library. */
bool pattern_mount(const uint8_t *data, size_t size)
{
    library = NULL;
    entries = version = 0;
    if (!data || size < HEADER || size > ARCHIVE_LIMIT || memcmp(data, "CAP1", 4) ||
        word(data + 8) != size || word(data + 20) > PATTERN_MAX_POINTS) return false;
    uint32_t count = word(data + 4), start = word(data + 12);
    if (!count || count > PATTERN_NONE || start > size || start < HEADER + RECORD * count ||
        pattern_crc32(data + HEADER, start - HEADER) != word(data + 16)) return false;
    uint32_t cursor = start;
    for (uint32_t i = 0; i < count; ++i) {
        const uint8_t *rec = data + HEADER + RECORD * i;
        uint32_t name = word(rec), off = word(rec + 4), len = word(rec + 8);
        if (name < HEADER + RECORD * count || name >= start || !data[name] ||
            !memchr(data + name, 0, start - name < 256u ? start - name : 256u) ||
            off != cursor || off > size || len < 4 || len > size - off) return false;
        cursor = (off + len + 3u) & ~3u;
    }
    if (cursor != size) return false;
    entries = count;
    version = word(data + 16);
    library = data;
    return true;
}

uint32_t pattern_count(void) { return entries; }
uint32_t pattern_version(void) { return version; }

bool pattern_lookup(uint32_t id, pattern_info *info)
{
    if (!info || id >= entries) return false;
    const uint8_t *rec = library + HEADER + RECORD * id;
    const uint8_t *p = library + word(rec + 4);
    info->path = (const char *)library + word(rec);
    info->points = p[0] | ((uint32_t)p[1] << 8);
    info->crc = word(rec + 12);
    return info->points != 0 && info->points <= PATTERN_MAX_POINTS;
}

static bool varint(const uint8_t **pos, const uint8_t *end, uint32_t *out)
{
    uint32_t n = 0;
    for (unsigned shift = 0; shift <= 28; shift += 7) {
        if (*pos >= end) return false;
        uint32_t b = *(*pos)++;
        if (shift == 28 && b > 15) return false;
        n |= (b & 127u) << shift;
        if (!(b & 128u)) {
            *out = n;
            return true;
        }
    }
    return false;
}

static int32_t unzig(uint32_t n)
{
    return (n & 1u) ? -(int32_t)(n >> 1) - 1 : (int32_t)(n >> 1);
}

uint32_t pattern_decode(uint32_t id, pattern_point *out, uint32_t capacity)
{
    pattern_info info;
    if (!out || !pattern_lookup(id, &info) || info.points > capacity) return 0;
    const uint8_t *rec = library + HEADER + RECORD * id;
    const uint8_t *p = library + word(rec + 4), *end = p + word(rec + 8);
    if (pattern_crc32(p, (size_t)(end - p)) != info.crc || p[2] > 50 || p[3]) return 0;
    uint32_t k = p[2], tick = 0;
    p += 4;
    double scale = 1.0 / (double)(UINT64_C(1) << k), x = 0, y = 0;
    for (uint32_t i = 0; i < info.points; ++i) {
        uint32_t dt, correction;
        if (!varint(&p, end, &dt) || !varint(&p, end, &correction) ||
            p == end || dt > 600000000u - tick) return 0;
        tick += dt;
        /* Exact binary time = (floor(tick * 2^k / 10000) + correction) / 2^k.
         * Split before shifting so the intermediate product fits in 64 bits. */
        uint64_t whole = tick / 10000;
        if (whole > (UINT64_MAX >> k)) return 0;
        uint64_t t = (whole << k) + (((uint64_t)(tick % 10000) << k) / 10000);
        int32_t r = unzig(correction);
        if ((r < 0 && t < (uint64_t)(-(int64_t)r)) || (r > 0 && t > UINT64_MAX - (uint32_t)r))
            return 0;
        t += r;
        unsigned code = *p++;
        if (code < 224) {
            x += (int)(code >> 5) - 3;
            y += (int)(code & 31) - 3;
        } else if (code == 254) {
            uint32_t a, b;
            if (!varint(&p, end, &a) || !varint(&p, end, &b)) return 0;
            x += unzig(a) / 1000000.0;
            y += unzig(b) / 1000000.0;
        } else if (code == 255 && end - p >= 16) {
            memcpy(&x, p, 8);
            memcpy(&y, p + 8, 8);
            p += 16;
        } else return 0;
        double ms = (double)t * scale;
        if ((i ? ms <= out[i - 1].t : ms != 0) || ms > 60000 ||
            !(x >= -1000000 && x <= 1000000 && y >= -1000000 && y <= 1000000)) return 0;
        out[i] = (pattern_point){ms, x, y};
    }
    return p == end ? info.points : 0;
}
