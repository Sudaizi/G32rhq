#ifndef FUSION_PREFERENCES_H
#define FUSION_PREFERENCES_H
#include <stdint.h>

/* Only noise ratio and trigger delay survive a reset, from keys or UDP. */
void preferences_init(void);
void preferences_changed(uint32_t now);
void preferences_poll(uint32_t now);
enum { PREF_SAVED = 0, PREF_PENDING = 1, PREF_ERROR = 2 };
uint8_t preferences_state(void);

#endif
