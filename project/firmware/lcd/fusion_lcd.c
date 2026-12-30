#include "fusion_lcd.h"
#include "board.h"
#include "noise.h"
#include "gd32h73x_75x_gpio.h"
#include "gd32h73x_75x_rcu.h"
#include "gd32h73x_75x_spi.h"
#include <stdbool.h>
#include <string.h>

/* P024C135 §2.0，以 FPC1 脚号为准。板上 LCD_RES 实际接 RS，
 * LCD_DC 未接屏。可将 PE7 飞线至 FPC1.2 (R35.1) 以提供硬复位。 */
#define LCD_SCK   GPIO_PIN_2
#define LCD_CS    GPIO_PIN_4
#define LCD_MOSI  GPIO_PIN_6
#define LCD_RESET GPIO_PIN_7
#define LCD_DC    GPIO_PIN_8
#define LCD_BL    GPIO_PIN_9
#define LCD_WIDTH 320u
#define LCD_HEIGHT 240u

static bool spi_ok;

static void bus_init(void)
{
    spi_parameter_struct config;
    const uint32_t control = LCD_CS | LCD_RESET | LCD_DC | LCD_BL;
    const uint32_t bus = LCD_SCK | LCD_MOSI;

    rcu_periph_clock_enable(RCU_GPIOE);
    gpio_bit_set(GPIOE, LCD_CS | LCD_DC);
    gpio_bit_reset(GPIOE, LCD_BL | LCD_RESET);
    gpio_output_options_set(GPIOE, GPIO_OTYPE_PP, GPIO_OSPEED_60MHZ, control | bus);
    gpio_mode_set(GPIOE, GPIO_MODE_OUTPUT, GPIO_PUPD_NONE, control);
    /* PE5 和 PE6 经 R11/R12 接同一根 SDA，PE5 不输出。 */
    gpio_mode_set(GPIOE, GPIO_MODE_INPUT, GPIO_PUPD_NONE, GPIO_PIN_5);
    gpio_af_set(GPIOE, GPIO_AF_5, bus);
    gpio_mode_set(GPIOE, GPIO_MODE_AF, GPIO_PUPD_NONE, bus);

    rcu_periph_clock_enable(RCU_SPI3);
    rcu_spi_clock_config(IDX_SPI3, RCU_SPISRC_APB2);
    spi_i2s_deinit(SPI3);
    spi_struct_para_init(&config);
    config.device_mode = SPI_MASTER;
    config.trans_mode = SPI_TRANSMODE_BDTRANSMIT;
    config.data_size = SPI_DATASIZE_8BIT;
    config.clock_polarity_phase = SPI_CK_PL_LOW_PH_1EDGE;
    config.endian = SPI_ENDIAN_MSB;
    config.nss = SPI_NSS_SOFT;
    /* ILI9341V §18.3.4，写周期至少 100 ns。APB2 150 MHz 时为 9.375 MHz。 */
    config.prescale = SPI_PSC_16;
    spi_init(SPI3, &config);
    spi_af_gpio_control(SPI3, SPI_GPIO_CONTROL);
    spi_byte_access_enable(SPI3);
    spi_nss_internal_high(SPI3);
    spi_ok = true;
}

/* 每次最多发送一行。SPI 故障时退出并保持背光关闭，避免阻塞网口和 USB。 */
static void transmit(const uint8_t *data, uint32_t count)
{
    if (!spi_ok || !count) return;
    uint32_t start = board_millis();
    spi_current_data_num_config(SPI3, count);
    spi_enable(SPI3);
    spi_master_transfer_start(SPI3, SPI_TRANS_START);
    while (count) {
        if (spi_i2s_flag_get(SPI3, SPI_FLAG_TP)) {
            spi_i2s_data_transmit(SPI3, *data++);
            --count;
        } else if (board_millis() - start >= 10u) {
            goto timeout;
        }
    }
    /* 最后一个字节移出后才能切 D/C 或释放 CS。 */
    while (!spi_i2s_flag_get(SPI3, SPI_FLAG_ET)) {
        if (board_millis() - start >= 10u) goto timeout;
    }
    spi_i2s_flag_clear(SPI3, SPI_FLAG_ET | SPI_FLAG_TXF);
    spi_disable(SPI3);
    return;

timeout:
    spi_disable(SPI3);
    gpio_bit_set(GPIOE, LCD_CS);
    gpio_bit_reset(GPIOE, LCD_BL);
    spi_ok = false;
}

static void begin_command(uint8_t cmd)
{
    gpio_bit_reset(GPIOE, LCD_CS | LCD_DC);
    transmit(&cmd, 1);
    gpio_bit_set(GPIOE, LCD_DC);
}

static void command(uint8_t cmd, const uint8_t *params, uint32_t len)
{
    begin_command(cmd);
    transmit(params, len);
    gpio_bit_set(GPIOE, LCD_CS);
}

static enum { RESET_LOW, RESET_HIGH, SOFTWARE_RESET, SLEEP_OUT, DRAW, BACKLIGHT, DONE } stage;
static uint32_t deadline;
static const char *ip;
static unsigned scale, y, end_y;
static char number[6], *digits;
static noise_config shown;

void fusion_lcd_init(const char *address, uint16_t port, const char *id)
{
    stage = DONE;
    spi_ok = false;
    if (!address || !id || strlen(id) != 36) return;
    ip = address;
    scale = strlen(ip) <= 12 ? 4 : 3;
    digits = number + 5;
    *digits = 0;
    do {
        *--digits = (char)('0' + port % 10);
        port /= 10;
    } while (port);
    bus_init();
    stage = RESET_LOW;
    deadline = board_millis() + 20u;
}

/* 5×7 行点阵，每行左侧像素在 bit4。仅包含屏幕用到的字符。 */
static const uint8_t glyphs['V' - '-' + 1][7] = {
    ['-' - '-'] = {0, 0, 0, 31, 0, 0, 0},
    ['.' - '-'] = {0, 0, 0, 0, 0, 12, 12},
    ['0' - '-'] = {14, 17, 19, 21, 25, 17, 14},
    ['1' - '-'] = {4, 12, 4, 4, 4, 4, 14},
    ['2' - '-'] = {14, 17, 1, 2, 4, 8, 31},
    ['3' - '-'] = {30, 1, 1, 14, 1, 1, 30},
    ['4' - '-'] = {2, 6, 10, 18, 31, 2, 2},
    ['5' - '-'] = {31, 16, 16, 30, 1, 1, 30},
    ['6' - '-'] = {14, 16, 16, 30, 17, 17, 14},
    ['7' - '-'] = {31, 1, 2, 4, 8, 8, 8},
    ['8' - '-'] = {14, 17, 17, 14, 17, 17, 14},
    ['9' - '-'] = {14, 17, 17, 15, 1, 1, 14},
    ['A' - '-'] = {14, 17, 17, 31, 17, 17, 17},
    ['B' - '-'] = {30, 17, 17, 30, 17, 17, 30},
    ['C' - '-'] = {15, 16, 16, 16, 16, 16, 15},
    ['D' - '-'] = {30, 17, 17, 17, 17, 17, 30},
    ['E' - '-'] = {31, 16, 16, 30, 16, 16, 31},
    ['F' - '-'] = {31, 16, 16, 30, 16, 16, 16},
    ['G' - '-'] = {15, 16, 16, 23, 17, 17, 15},
    ['H' - '-'] = {17, 17, 17, 31, 17, 17, 17},
    ['I' - '-'] = {14, 4, 4, 4, 4, 4, 14},
    ['M' - '-'] = {17, 27, 21, 21, 17, 17, 17},
    ['N' - '-'] = {17, 25, 25, 21, 19, 19, 17},
    ['O' - '-'] = {14, 17, 17, 17, 17, 17, 14},
    ['P' - '-'] = {30, 17, 17, 30, 16, 16, 16},
    ['R' - '-'] = {30, 17, 17, 30, 20, 18, 17},
    ['S' - '-'] = {15, 16, 16, 14, 1, 1, 30},
    ['T' - '-'] = {31, 4, 4, 4, 4, 4, 4},
    ['U' - '-'] = {17, 17, 17, 17, 17, 17, 14},
    ['V' - '-'] = {17, 17, 17, 17, 17, 10, 4},
};

/* 在小端 MCU 上按 SPI 的高字节优先顺序存放 RGB565。 */
#define COLOR(c) ((uint16_t)((((c) & 255u) << 8) | ((c) >> 8)))
#define BG       COLOR(0x08C4u)
#define RULE     COLOR(0x228Au)
#define LABEL    COLOR(0x5EDBu)
#define TEXT     COLOR(0xF7BEu)
#define MUTED    COLOR(0xA638u)
static uint16_t line[LCD_WIDTH];

static void text(unsigned y, unsigned top, unsigned x, const char *s,
                 unsigned limit, unsigned scale, uint16_t color)
{
    if (y < top || y - top >= 7u * scale) return;
    unsigned row = (y - top) / scale;
    while (limit && *s && x + 5u * scale <= LCD_WIDTH) {
        char c = *s++;
        if (c >= 'a' && c <= 'f') c -= 'a' - 'A';
        if ((c >= '-' && c <= 'V') || c == '%') {
            static const uint8_t percent[7] = {25, 26, 2, 4, 8, 11, 19};
            unsigned bits = c == '%' ? percent[row] : glyphs[c - '-'][row];
            for (unsigned col = 0; col < 5; ++col) {
                if (bits & (16u >> col)) {
                    for (unsigned i = 0; i < scale; ++i)
                        line[x + col * scale + i] = color;
                }
            }
        }
        x += 6u * scale;
        --limit;
    }
}

/* Right-align one to three digits. A delay of 10 ms must fit both digits. */
static void setting_value(unsigned top, uint8_t value, const char *unit)
{
    if (y < top || y >= top + 14u) return;
    char digits_buf[4];
    char *p = digits_buf + 3;
    *p = 0;
    do {
        *--p = (char)('0' + value % 10u);
        value /= 10u;
    } while (value);
    text(y, top, 266u - 12u * (unsigned)(digits_buf + 3 - p), p, 3, 2, TEXT);
    text(y, top, 278, unit, 2, 2, MUTED);
}

bool fusion_lcd_poll(void)
{
    static const uint8_t orientation = FUSION_LCD_MADCTL;
    static const uint8_t rgb565 = 0x55;
    static const uint8_t columns[] = {0, 0, (LCD_WIDTH - 1) >> 8, (LCD_WIDTH - 1) & 255};
    static const uint8_t rows[] = {0, 0, 0, LCD_HEIGHT - 1};
    static const uint8_t settings_rows[] = {0, 155, 0, 223};
    if (!spi_ok) return false;
    if (stage == DONE) {
        /* Read the same values for keys and UDP. Finish each draw from one
         * snapshot, then pick up any intervening changes on the next poll. */
        noise_config current;
        noise_get_config(&current);
        if (current.ratio == shown.ratio && current.trigger_ms == shown.trigger_ms &&
            current.selected == shown.selected) return false;
        shown = current;
        command(0x2A, columns, sizeof columns);
        command(0x2B, settings_rows, sizeof settings_rows);
        begin_command(0x2C);
        y = settings_rows[1];
        end_y = settings_rows[3] + 1u;
        stage = DRAW;
        return spi_ok;
    }
    if (stage != DRAW && (int32_t)(board_millis() - deadline) < 0) return true;
    switch (stage) {
    case RESET_LOW:
        gpio_bit_set(GPIOE, LCD_RESET);
        stage = RESET_HIGH;
        deadline = board_millis() + 125u;
        break;
    case RESET_HIGH:
        command(0x01, NULL, 0);
        stage = SOFTWARE_RESET;
        deadline = board_millis() + 125u;
        break;
    case SOFTWARE_RESET:
        command(0x11, NULL, 0);
        stage = SLEEP_OUT;
        deadline = board_millis() + 125u;
        break;
    case SLEEP_OUT:
        command(0x36, &orientation, 1);
        command(0x3A, &rgb565, 1);
        command(FUSION_LCD_INVERT ? 0x21 : 0x20, NULL, 0);
        command(0x2A, columns, sizeof columns);
        command(0x2B, rows, sizeof rows);
        begin_command(0x2C);
        y = 0;
        end_y = LCD_HEIGHT;
        noise_get_config(&shown);
        stage = DRAW;
        break;
    case DRAW:
        for (unsigned x = 0; x < LCD_WIDTH; ++x) {
            bool rule = (y == 40 || y == 140 || y == 188) &&
                        x >= 18 && x < 302;
            bool noise_bar = y >= 172 && y < 182 && x >= 18 && x < 302;
            bool trigger_bar = y >= 214 && y < 224 && x >= 18 && x < 302;
            if (noise_bar) {
                unsigned width = (unsigned)shown.ratio * 284u / NOISE_RATIO_MAX;
                line[x] = (x - 18u < width) ?
                          (shown.selected ? TEXT : LABEL) : RULE;
            } else if (trigger_bar) {
                unsigned width = (unsigned)(shown.trigger_ms - NOISE_TRIGGER_MIN) * 284u /
                                 (NOISE_TRIGGER_MAX - NOISE_TRIGGER_MIN);
                line[x] = (x - 18u < width) ?
                          (shown.selected ? LABEL : TEXT) : RULE;
            } else {
                line[x] = rule ? RULE : BG;
            }
        }
        text(y, 15, 18, "FUSION", 6, 2, TEXT);
        text(y, 15, 208, "USB2 ETH", 8, 2, MUTED);
        text(y, 48, 18, "IPV4", 4, 2, LABEL);
        text(y, 68, 18, ip, 15, scale, TEXT);
        text(y, 116, 18, "UDP PORT", 8, 2, LABEL);
        text(y, 113, 134, digits, 5, 3, TEXT);
        text(y, 155, 18, "NOISE", 5, 2, shown.selected ? TEXT : LABEL);
        setting_value(155, shown.ratio, "%");
        text(y, 194, 18, "TRIGGER", 7, 2, shown.selected ? LABEL : TEXT);
        setting_value(194, shown.trigger_ms, "MS");
        transmit((const uint8_t *)line, sizeof line);
        if (++y == end_y && spi_ok) {
            gpio_bit_set(GPIOE, LCD_CS);
            if (end_y != LCD_HEIGHT) {
                stage = DONE;
                break;
            }
            command(0x29, NULL, 0);
            deadline = board_millis() + 20u;
            stage = BACKLIGHT;
        }
        break;
    case BACKLIGHT:
        gpio_bit_set(GPIOE, LCD_BL);
        stage = DONE;
        break;
    default:
        return false;
    }
    return spi_ok && stage != DONE;
}
