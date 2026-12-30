#ifndef USB_CONF_H
#define USB_CONF_H
#include <stddef.h>
#include <stdint.h>
#include "gd32h73x_75x.h"

#define USE_HOST_MODE
#define USE_DEVICE_MODE
#define USE_USB_HS
#define USB_EMBEDDED_HS_PHY_ENABLED
#define USB_EMBEDDED_FS_PHY_ENABLED
#define USB_LOW_POWER 0U
#define USB_SOF_OUTPUT 0U
#define LPM_ENABLED 0U
#define USB_RX_FIFO_SIZE 512U
#define USB_HTX_NPFIFO_SIZE 256U
#define USB_HTX_PFIFO_SIZE 256U
#define RX_FIFO_SIZE 512U
#define TX0_FIFO_SIZE 64U
#define TX1_FIFO_SIZE 64U
#define TX2_FIFO_SIZE 64U
#define TX3_FIFO_SIZE 64U
#define TX4_FIFO_SIZE 64U
#define TX5_FIFO_SIZE 64U
#define TX6_FIFO_SIZE 64U
#define TX7_FIFO_SIZE 64U
#endif
