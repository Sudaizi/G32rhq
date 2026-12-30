#ifndef FUSION_PATTERN_H
#define FUSION_PATTERN_H
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define PATTERN_MAX_POINTS 12474u
#define PATTERN_NONE 65535u
#define PATTERN_SESSION_MS 1000u

typedef struct {
    uint32_t id, mode, dpi, yaw_milli, pitch_milli, ads_milli;
    uint32_t multiplier_e8, fov_milli, trim_x, trim_y, reference_dpi;
} pattern_config;

typedef struct {
    const char *path;
    uint32_t points, crc;
} pattern_info;

typedef struct {
    pattern_config config;
    uint32_t steps;
    bool firing;
} pattern_status;

void pattern_init(void);
bool pattern_mount(const uint8_t *data, size_t size);
uint32_t pattern_count(void);
uint32_t pattern_version(void);
bool pattern_lookup(uint32_t id, pattern_info *info);
uint32_t pattern_crc32(const uint8_t *data, size_t len);

/* Foreground preparation writes only the inactive plan. Commit with USB IRQ masked. */
const char *pattern_prepare(const pattern_config *cfg);
void pattern_commit(void);
void pattern_stop(void);
bool pattern_selected(void);
void pattern_snapshot(pattern_status *state);
void pattern_buttons(uint8_t buttons, uint32_t now);
void pattern_reset_buttons(void);
bool pattern_take(uint32_t now, int16_t *dx, int16_t *dy);

#endif
