#include "gd32h73x_75x.h"
#include "board.h"
#include "control.h"
#include "noise.h"
#include "preferences.h"
#include "fusion_net.h"
#include "fusion_lcd.h"
#include "bridge.h"

int main(void)
{
    uint32_t uid[3];
    board_init();
    board_uid(uid);
    control_init(uid);
    preferences_init();
    /* USB 先独立启动。链路协商和屏幕复位均不作为开始枚举鼠标的条件。 */
    bridge_init();
    fusion_net_init();
    fusion_lcd_init(FUSION_IP_TEXT, FUSION_PORT, control_uuid());
    for (;;) {
        bridge_poll(board_millis());
        fusion_net_poll();
        /* USB 控制请求可能耗时，按键消抖按实际采样时刻计时。 */
        uint32_t keys = board_keys_poll(board_millis());
        if (noise_handle_keys(keys) && keys != BOARD_KEY3_SHORT) {
            preferences_changed(board_millis());
        }
        preferences_poll(board_millis());
        fusion_lcd_poll();
        __WFE(); /* ENET 收包与 USB 控制请求可立即唤醒，USB 报告在 IRQ 内处理。 */
    }
}
