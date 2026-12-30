#ifndef FUSION_BOARD_H
#define FUSION_BOARD_H
#include <stdint.h>
void board_init(void);
uint32_t board_millis(void);
void board_delay_ms(uint32_t ms);
void board_uid(uint32_t words[3]);

/* PD3、PD4 在确认按下时立即调节。PD5 的短按与长按只会报告其一。 */
#define BOARD_KEY1_PRESS  (1u << 0)
#define BOARD_KEY2_PRESS  (1u << 1)
#define BOARD_KEY3_SHORT  (1u << 2)
#define BOARD_KEY1_REPEAT (1u << 3)
#define BOARD_KEY2_REPEAT (1u << 4)
#define BOARD_KEY3_LONG   (1u << 5)
uint32_t board_keys_poll(uint32_t now);
#endif
