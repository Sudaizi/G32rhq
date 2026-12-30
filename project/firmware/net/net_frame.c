/* 仅用于 USB2 点对点回路。只应答 ARP、ICMP Echo 和本机控制端口。 */
#include "net_frame.h"
#include "fusion_net.h"
#include "control.h"
#include <string.h>

#define IP_BYTES(a, b, c, d) {a, b, c, d}
static const uint8_t ip[4] = FUSION_IP(IP_BYTES);
static const uint8_t broadcast[6] = {255, 255, 255, 255, 255, 255};
static const uint8_t zero[6] = {0};

static uint16_t get16(const uint8_t *p)
{
    return (uint16_t)(((uint16_t)p[0] << 8) | p[1]);
}

static void put16(uint8_t *p, uint16_t v)
{
    p[0] = (uint8_t)(v >> 8);
    p[1] = (uint8_t)v;
}

/* IPv4、ICMP 和 UDP 都按网络字节序计算反码校验。 */
static uint16_t checksum(const uint8_t *p, size_t n, uint32_t sum)
{
    for (; n >= 2; n -= 2, p += 2) {
        sum += get16(p);
    }
    if (n) {
        sum += (uint32_t)p[0] << 8;
    }
    while (sum >> 16) {
        sum = (sum & 0xffffu) + (sum >> 16);
    }
    return (uint16_t)~sum;
}

static int local_peer(const uint8_t *src)
{
    return !memcmp(src, ip, 3) && src[3] && src[3] != 255 && src[3] != ip[3];
}

static size_t arp_reply(const uint8_t *in, uint8_t *out, const uint8_t *mac)
{
    /* 允许地址冲突检测请求的 0.0.0.0 源地址。 */
    if (get16(in) != 1 || get16(in + 2) != 0x0800 || get16(in + 4) != 0x0604 ||
        get16(in + 6) != 1 || memcmp(in + 24, ip, 4) ||
        (!local_peer(in + 14) && memcmp(in + 14, zero, 4))) {
        return 0;
    }
    memcpy(out, in, 6);
    put16(out + 6, 2);
    memcpy(out + 8, mac, 6);
    memcpy(out + 14, ip, 4);
    memcpy(out + 18, in + 8, 10);
    return 28;
}

static size_t udp_reply(const uint8_t *in, size_t n, uint8_t *out,
                        const uint8_t *src_ip, uint32_t now_ms)
{
    /* 回复时 IP 地址对调，伪首部之和不变，只需更新长度。 */
    uint32_t pseudo = 17u + get16(ip) + get16(ip + 2) +
                      get16(src_ip) + get16(src_ip + 2);
    if (!get16(in) || get16(in + 2) != FUSION_PORT || get16(in + 4) != n ||
        (get16(in + 6) && checksum(in, n, pseudo + (uint32_t)n))) {
        return 0;
    }
    const size_t cap = NET_FRAME_MAX - 14 - 20 - 8;
    control_peer(((uint32_t)get16(src_ip) << 16) | get16(src_ip + 2), get16(in));
    size_t len;
    /* 二进制回环测试与配置命令分开，不延长控制会话。 */
    if (n >= 16 && !memcmp(in + 8, "F2 ECHO ", 8)) {
        len = n - 8;
        memcpy(out + 8, in + 8, len);
    } else {
        len = control_handle(in + 8, n - 8, out + 8, cap, now_ms);
    }
    if (!len || len > cap) {
        return 0;
    }
    len += 8;
    put16(out, FUSION_PORT);
    put16(out + 2, get16(in));
    put16(out + 4, (uint16_t)len);
    put16(out + 6, 0);
    uint16_t sum = checksum(out, len, pseudo + (uint32_t)len);
    put16(out + 6, sum ? sum : 0xffffu);
    return len;
}

static size_t ipv4_reply(const uint8_t *in, size_t bytes, uint8_t *out,
                         uint32_t now_ms)
{
    /* 直连小报文，不接收 IP 选项或分片。尾部可能含以太网填充。 */
    if (bytes < 28 || in[0] != 0x45 || get16(in + 2) < 28 ||
        get16(in + 2) > bytes || (get16(in + 6) & 0xbfffu) || !in[8] ||
        memcmp(in + 16, ip, 4) || !local_peer(in + 12) || checksum(in, 20, 0)) {
        return 0;
    }
    size_t n = get16(in + 2) - 20u;
    if (in[9] == 1 && get16(in + 20) == 0x0800 && !checksum(in + 20, n, 0)) {
        memcpy(out + 20, in + 20, n);
        memset(out + 20, 0, 4);
        put16(out + 22, checksum(out + 20, n, 0));
    } else if (in[9] == 17) {
        n = udp_reply(in + 20, n, out + 20, in + 12, now_ms);
        if (!n) {
            return 0;
        }
    } else {
        return 0;
    }
    memset(out, 0, 20);
    out[0] = 0x45;
    put16(out + 2, (uint16_t)(20 + n));
    put16(out + 6, 0x4000); /* DF */
    out[8] = 64;
    out[9] = in[9];
    memcpy(out + 12, ip, 4);
    memcpy(out + 16, in + 12, 4);
    put16(out + 10, checksum(out, 20, 0));
    return 20 + n;
}

size_t net_frame_reply(const uint8_t *rx, size_t len, uint8_t *tx,
                       const uint8_t mac[6], uint32_t now_ms)
{
    if (len < 42 || len > NET_FRAME_MAX || (rx[6] & 1) ||
        !memcmp(rx + 6, zero, 6) || !memcmp(rx + 6, mac, 6)) {
        return 0;
    }
    size_t n;
    uint16_t protocol = get16(rx + 12);
    if (protocol == 0x0806 && (!memcmp(rx, broadcast, 6) || !memcmp(rx, mac, 6)) &&
        !memcmp(rx + 6, rx + 22, 6)) {
        n = arp_reply(rx + 14, tx + 14, mac);
    } else if (protocol == 0x0800 && !memcmp(rx, mac, 6)) {
        n = ipv4_reply(rx + 14, len - 14, tx + 14, now_ms);
    } else {
        return 0;
    }
    if (!n) {
        return 0;
    }
    memcpy(tx, rx + 6, 6);
    memcpy(tx + 6, mac, 6);
    put16(tx + 12, protocol);
    n += 14;
    if (n < 60) {
        memset(tx + n, 0, 60 - n);
        n = 60;
    }
    return n;
}
