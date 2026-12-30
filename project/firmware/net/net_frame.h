#ifndef NET_FRAME_H
#define NET_FRAME_H

#include <stddef.h>
#include <stdint.h>

/* 不计前导码和 FCS。rx 和 tx 不重叠，tx 至少有 NET_FRAME_MAX 字节。 */
#define NET_FRAME_MAX 1514u
size_t net_frame_reply(const uint8_t *rx, size_t len, uint8_t *tx,
                       const uint8_t mac[6], uint32_t now_ms);

#endif
