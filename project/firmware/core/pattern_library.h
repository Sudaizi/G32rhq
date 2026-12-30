#ifndef FUSION_PATTERN_LIBRARY_H
#define FUSION_PATTERN_LIBRARY_H
#include "pattern.h"

typedef struct { double t, x, y; } pattern_point;

void pattern_library_init(void);
/* Returns the original point count. Zero indicates a missing or damaged block. */
uint32_t pattern_decode(uint32_t id, pattern_point *out, uint32_t capacity);
#endif
