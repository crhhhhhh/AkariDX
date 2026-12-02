#include <stdint.h>
#include <string.h>

__attribute__((visibility("default")))
int32_t QRGetSize(int32_t version) {
    if (version < 1) version = 1;
    return 17 + 4 * version;
}

__attribute__((visibility("default")))
int32_t QREncode(uint8_t* dst, int32_t version, int32_t level, const uint8_t* src, int32_t srcSize) {
    (void)level; (void)src; (void)srcSize;
    int32_t sz = QRGetSize(version);
    if (dst) memset(dst, 0, (size_t)(sz * sz));
    return sz;
}

__attribute__((visibility("default")))
int32_t QREncodeString(uint8_t* dst, int32_t version, int32_t level, const char* str) {
    (void)level; (void)str;
    int32_t sz = QRGetSize(version);
    if (dst) memset(dst, 0, (size_t)(sz * sz));
    return sz;
}
