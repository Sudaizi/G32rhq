#ifndef FUSION_NET_H
#define FUSION_NET_H

#include <stddef.h>
#include <stdint.h>

/* USB2 直连网段为 /24，地址同时用于屏幕和报文。 */
#define FUSION_IP(APPLY) APPLY(192, 168, 77, 1)
#define FUSION_DOTTED(a, b, c, d) #a "." #b "." #c "." #d
#define FUSION_IP_TEXT FUSION_IP(FUSION_DOTTED)
#define FUSION_PORT 4759u

void fusion_net_init(void);
void fusion_net_poll(void);
size_t fusion_net_report(uint32_t seq, uint8_t *dst, size_t cap);

#endif
