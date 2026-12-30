#include "preferences.h"
#include "noise.h"
#include "pattern.h"
#include "click.h"
#include <stdbool.h>
#include <string.h>
#ifdef GD32H73X_75X
#include "gd32h73x_75x_fmc.h"
#endif

/* Two 4 KiB sectors inside the reserved 64 KiB. Never erase the sector that
 * contains the last verified record. One 64-bit program per aligned half. */
enum { BASE = 0x083B0000u, SECTOR = 4096u, SLOT = 16u, COUNT = SECTOR * 2u / SLOT };
enum { QUIET_MS = 1500, RETRY_MS = 5000 };
typedef struct { uint32_t seq, values, crc, commit; } record;
#if defined(GD32H73X_75X) || defined(PREFERENCES_TEST)
static uint32_t seq, saved, due;
static unsigned latest;
static uint8_t state, failures;
#endif

#ifdef GD32H73X_75X
static record read_slot(unsigned i)
{
    const volatile record *p = (const volatile record *)(uintptr_t)(BASE + i * SLOT);
    return *p;
}

static bool write_slot(unsigned i, bool erase, const record *r)
{
    if (i >= COUNT || (erase && (i * SLOT) % SECTOR)) return false;
    uint32_t addr = BASE + i * SLOT;
    fmc_unlock();
    fmc_flag_clear(FMC_FLAG_END);
    fmc_flag_clear(FMC_FLAG_WPERR);
    fmc_flag_clear(FMC_FLAG_PGSERR);
    bool ok = !erase || fmc_sector_erase(addr) == FMC_READY;
    if (ok) ok = fmc_doubleword_program(addr, ((uint64_t)r->values << 32) | r->seq) == FMC_READY;
    if (ok) ok = fmc_doubleword_program(addr + 8, ((uint64_t)r->commit << 32) | r->crc) == FMC_READY;
    fmc_lock();
    __DSB();
    return ok;
}
#elif defined(PREFERENCES_TEST)
/* The test supplies an in-memory NOR flash with interrupted-write injection. */
extern void prefs_read(uint32_t addr, void *buf);
extern bool prefs_write(uint32_t addr, bool erase, const void *buf);
static record read_slot(unsigned i)
{
    record r;
    prefs_read(BASE + i * SLOT, &r);
    return r;
}
static bool write_slot(unsigned i, bool erase, const record *r)
{
    return prefs_write(BASE + i * SLOT, erase, r);
}
#else
/* Host protocol builds have no persistent storage. */
void preferences_changed(uint32_t now) { (void)now; }
uint8_t preferences_state(void) { return PREF_SAVED; }
#endif

#if defined(GD32H73X_75X) || defined(PREFERENCES_TEST)
static uint32_t current(void)
{
    noise_config c;
    noise_get_config(&c);
    return UINT32_C(0xF2010000) | ((uint32_t)c.trigger_ms << 8) | c.ratio;
}

static bool valid(const record *r)
{
    uint8_t ms = (uint8_t)(r->values >> 8);
    return (r->values >> 16) == 0xF201 && (uint8_t)r->values <= NOISE_RATIO_MAX &&
           ms >= NOISE_TRIGGER_MIN && ms <= NOISE_TRIGGER_MAX &&
           r->commit == ~r->crc && pattern_crc32((const uint8_t *)r, 8) == r->crc;
}

static bool blank(unsigned i)
{
    record r = read_slot(i);
    return (r.seq & r.values & r.crc & r.commit) == UINT32_MAX;
}

void preferences_init(void)
{
    state = PREF_SAVED;
    failures = 0;
    latest = COUNT;
    seq = 0;
    saved = current();
    for (unsigned i = 0; i < COUNT; ++i) {
        record r = read_slot(i);
        if (valid(&r) && (latest == COUNT || (int32_t)(r.seq - seq) > 0)) {
            latest = i;
            seq = r.seq;
            saved = r.values;
        }
    }
    noise_set_config((uint8_t)saved, (uint8_t)(saved >> 8));
}

void preferences_changed(uint32_t now)
{
    state = current() == saved ? PREF_SAVED : PREF_PENDING;
    failures = 0;
    due = now + QUIET_MS;
}

uint8_t preferences_state(void) { return state; }

void preferences_poll(uint32_t now)
{
    if (state == PREF_SAVED || failures >= 3 || (int32_t)(now - due) < 0) return;
    pattern_status status;
    pattern_snapshot(&status);
    if (status.firing || click_active()) return;

    unsigned i = latest == COUNT ? 0 : latest + 1;
    unsigned end = latest < COUNT / 2 ? COUNT / 2 : COUNT;
    while (i < end && !blank(i)) ++i;
    bool erase = false;
    if (i == end) {
        i = end % COUNT;
        erase = !blank(i);
        /* An interrupted erase can leave the first slot blank. */
        for (unsigned j = 1; !erase && j < COUNT / 2; ++j) erase = !blank(i + j);
    }
    record r = {seq + 1, current(), 0, 0};
    r.crc = pattern_crc32((const uint8_t *)&r, 8);
    r.commit = ~r.crc;
    if (write_slot(i, erase, &r)) {
        record check = read_slot(i);
        if (!memcmp(&r, &check, sizeof r) && valid(&check)) {
            latest = i;
            seq = r.seq;
            saved = r.values;
            state = PREF_SAVED;
            return;
        }
    }
    ++failures;
    state = PREF_ERROR;
    due = now + RETRY_MS;
}
#endif
