#include "board.h"
#include <stdbool.h>
#include "gd32h73x_75x.h"
#include "gd32h73x_75x_gpio.h"
#include "gd32h73x_75x_rcu.h"

static volatile uint32_t ticks;

#define KEY_PINS (GPIO_PIN_3 | GPIO_PIN_4 | GPIO_PIN_5)
#define KEY_DEBOUNCE_MS 20u
#define KEY_HOLD_MS    500u
#define KEY_REPEAT_MS   50u

typedef struct {
    bool raw_down, down, long_sent;
    uint32_t changed_at, due;
} key_state;

static key_state keys[3];

/* PD3/PD4/PD5 松开时内部下拉，按下时经开关接通外部 10 kΩ 上拉。 */
static uint32_t keys_down(void)
{
    return gpio_input_port_get(GPIOD) & KEY_PINS;
}

void board_init(void)
{
    SystemCoreClockUpdate();
    /* USBHS0/USBHS1 直接 DMA 访问全局缓冲区。EIDE 的 scatter 文件把
     * bridge/host/device 的 .bss 放在 0x24000000 AXI SRAM，不能让这块区域
     * 留在 D-Cache 中，否则控制传输和 HID 报告会出现旧缓存与 DMA 数据不
     * 一致，表现为接收器枚举成功但鼠标长期消失。先将整个 1 MiB AXI SRAM
     * 设为 Normal/non-cacheable，保证两个 USB 控制器的 DMA 一致性。 */
    ARM_MPU_Disable();
    ARM_MPU_SetRegion(ARM_MPU_RBAR(1, 0x24000000u),
                      ARM_MPU_RASR(1, ARM_MPU_AP_FULL, 1, 1, 0, 0, 0, ARM_MPU_REGION_SIZE_1MB));
    /* ENET DMA 专用 16 KiB。 */
    ARM_MPU_SetRegion(ARM_MPU_RBAR(0, 0x30000000u),
                      ARM_MPU_RASR(1, ARM_MPU_AP_FULL, 1, 1, 0, 0, 0, ARM_MPU_REGION_SIZE_16KB));
    /* 最后一段 Flash 仅保存按键调整的两个值，写后直接读回校验。 */
    ARM_MPU_SetRegion(ARM_MPU_RBAR(2, 0x083B0000u),
                      ARM_MPU_RASR(1, ARM_MPU_AP_FULL, 1, 1, 0, 0, 0, ARM_MPU_REGION_SIZE_64KB));
    ARM_MPU_Enable(MPU_CTRL_PRIVDEFENA_Msk);
    SCB_EnableICache();
    SCB_EnableDCache();
    CoreDebug->DEMCR |= CoreDebug_DEMCR_TRCENA_Msk;
    DWT->CYCCNT = 0;
    DWT->CTRL |= DWT_CTRL_CYCCNTENA_Msk;
    SysTick_Config(SystemCoreClock / 1000u);

    rcu_periph_clock_enable(RCU_GPIOD);
    gpio_mode_set(GPIOD, GPIO_MODE_INPUT, GPIO_PUPD_PULLDOWN, KEY_PINS);
    uint32_t pressed = keys_down(), now = ticks;
    for (unsigned i = 0; i < sizeof keys / sizeof keys[0]; ++i) {
        /* 上电瞬间的高电平也必须经过消抖，避免误触发。 */
        keys[i] = (key_state){.raw_down = (pressed & (GPIO_PIN_3 << i)) != 0,
                              .changed_at = now};
    }
}

void SysTick_Handler(void) { ++ticks; }
uint32_t board_millis(void) { return ticks; }
void board_delay_ms(uint32_t ms)
{
    uint32_t start = ticks;
    while (ticks - start < ms) __WFI();
}

void board_uid(uint32_t words[3])
{
    /* GD32H737/757/759 user manual 1.10.2 */
    const volatile uint32_t *id = (const volatile uint32_t *)0x1FF0F7E8u;
    for (unsigned i = 0; i < 3; ++i) words[i] = id[i];
}

uint32_t board_keys_poll(uint32_t now)
{
    uint32_t pressed = keys_down(), events = 0;
    for (unsigned i = 0; i < sizeof keys / sizeof keys[0]; ++i) {
        key_state *key = &keys[i];
        bool down = (pressed & (GPIO_PIN_3 << i)) != 0;
        if (down != key->raw_down) {
            key->raw_down = down;
            key->changed_at = now;
        }
        if (down != key->down) {
            if (now - key->changed_at < KEY_DEBOUNCE_MS) continue;
            key->down = down;
            if (down) {
                key->long_sent = false;
                key->due = key->changed_at + KEY_HOLD_MS;
                if (i == 0) events |= BOARD_KEY1_PRESS;
                if (i == 1) events |= BOARD_KEY2_PRESS;
            } else if (i == 2 && !key->long_sent) {
                /* PD5 短按与长按互斥，用释放沿判定，扣除释放消抖时间。 */
                events |= (int32_t)(key->changed_at - key->due) >= 0
                          ? BOARD_KEY3_LONG : BOARD_KEY3_SHORT;
            }
        }
        if (!down || (int32_t)(now - key->due) < 0) continue;
        if (i == 2) {
            if (!key->long_sent) events |= BOARD_KEY3_LONG;
            key->long_sent = true;
        } else {
            events |= i == 0 ? BOARD_KEY1_REPEAT : BOARD_KEY2_REPEAT;
            key->due = now + KEY_REPEAT_MS;
        }
    }
    return events;
}
