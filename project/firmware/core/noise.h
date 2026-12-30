#ifndef FUSION_NOISE_H
#define FUSION_NOISE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

enum { NOISE_RATIO_MAX = 100, NOISE_TRIGGER_MIN = 1, NOISE_TRIGGER_MAX = 10 };

typedef struct {
    uint8_t ratio;
    uint8_t trigger_ms;
    uint8_t selected;
} noise_config;

void noise_init(const uint32_t uid[3]);
/* Validate both inputs before changing either. Preserve the key selection. */
bool noise_set_config(uint32_t ratio, uint32_t trigger_ms);
void noise_reset(void);
bool noise_handle_keys(uint32_t events);
void noise_get_config(noise_config *config);
uint8_t noise_trigger_ms(void);
void noise_apply(int16_t *dx, int16_t *dy, const uint8_t *report, size_t len, uint32_t now);

#endif
