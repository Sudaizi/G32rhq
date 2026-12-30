#ifndef FUSION_USBD_TRANSC_H
#define FUSION_USBD_TRANSC_H
#include "drv_usb_hw.h"
void usbd_setup_transc(usb_core_driver *d);
void usbd_in_transc(usb_core_driver *d, uint8_t ep);
void usbd_out_transc(usb_core_driver *d, uint8_t ep);
#endif
