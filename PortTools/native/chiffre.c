#include <stdint.h>
#include <string.h>

/* ============================================================================
 * Standard RFC 7693 BLAKE2b + FIPS 197 AES-128/256 CBC for Ongeki libchiffre.so
 * ============================================================================ */

static const uint64_t blake2b_iv[8] = {
    0x6a09e667f3bcc908ULL, 0xbb67ae8584caa73bULL,
    0x3c6ef372fe94f82bULL, 0xa54ff53a5f1d36f1ULL,
    0x510e527fade682d1ULL, 0x9b05688c2b3e6c1fULL,
    0x1f83d9abfb41bd6bULL, 0x5be0cd19137e2179ULL
};

static const uint8_t blake2b_sigma[12][16] = {
    { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,10,11,12,13,14,15},
    {14,10, 4, 8, 9,15,13, 6, 1,12, 0, 2,11, 7, 5, 3},
    {11, 8,12, 0, 5, 2,15,13,10,14, 3, 6, 7, 1, 9, 4},
    { 7, 9, 3, 1,13,12,11,14, 2, 6, 5,10, 4, 0,15, 8},
    { 9, 0, 5, 7, 2, 4,10,15,14, 1,11,12, 6, 8, 3,13},
    { 2,12, 6,10, 0,11, 8, 3, 4,13, 7, 5,15,14, 1, 9},
    {12, 5, 1,15,14,13, 4,10, 0, 7, 6, 3, 9, 2, 8,11},
    {13,11, 7,14,12, 1, 3, 9, 5, 0,15, 4, 8, 6, 2,10},
    { 6,15,14, 9,11, 3, 0, 8,12, 2,13, 7, 1, 4,10, 5},
    {10, 2, 8, 4, 7, 6, 1, 5,15,11, 9,14, 3,12,13, 0},
    { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,10,11,12,13,14,15},
    {14,10, 4, 8, 9,15,13, 6, 1,12, 0, 2,11, 7, 5, 3}
};

static inline uint64_t rotr64(uint64_t x, int n) { return (x >> n) | (x << (64 - n)); }

static void blake2b_compress(uint64_t h[8], const uint8_t block[128], uint64_t t0, uint64_t t1, int last) {
    uint64_t m[16], v[16];
    for (int i = 0; i < 16; i++) {
        uint64_t w = 0;
        for (int b = 0; b < 8; b++) w |= ((uint64_t)block[i * 8 + b]) << (b * 8);
        m[i] = w;
    }
    for (int i = 0; i < 8; i++) { v[i] = h[i]; v[i + 8] = blake2b_iv[i]; }
    v[12] ^= t0;
    v[13] ^= t1;
    if (last) v[14] = ~v[14];

#define G(r, i, a, b, c, d) do { \
    a = a + b + m[blake2b_sigma[r][2*i+0]]; d = rotr64(d ^ a, 32); \
    c = c + d;                              b = rotr64(b ^ c, 24); \
    a = a + b + m[blake2b_sigma[r][2*i+1]]; d = rotr64(d ^ a, 16); \
    c = c + d;                              b = rotr64(b ^ c, 63); \
} while(0)

    for (int r = 0; r < 12; r++) {
        G(r, 0, v[0], v[4], v[ 8], v[12]);
        G(r, 1, v[1], v[5], v[ 9], v[13]);
        G(r, 2, v[2], v[6], v[10], v[14]);
        G(r, 3, v[3], v[7], v[11], v[15]);
        G(r, 4, v[0], v[5], v[10], v[15]);
        G(r, 5, v[1], v[6], v[11], v[12]);
        G(r, 6, v[2], v[7], v[ 8], v[13]);
        G(r, 7, v[3], v[4], v[ 9], v[14]);
    }
#undef G
    for (int i = 0; i < 8; i++) h[i] ^= v[i] ^ v[i + 8];
}

static void blake2b_hash(uint8_t* out, int outlen, const uint8_t* in, int inlen, const uint8_t* key, int keylen) {
    if (!out || outlen <= 0 || outlen > 64) return;
    if (keylen < 0) keylen = 0;
    if (keylen > 64) keylen = 64;
    if (inlen < 0) inlen = 0;

    uint64_t h[8];
    memcpy(h, blake2b_iv, sizeof(h));
    h[0] ^= 0x01010000ULL ^ ((uint64_t)keylen << 8) ^ (uint64_t)outlen;

    uint8_t buf[128];
    int buflen = 0;
    uint64_t t0 = 0, t1 = 0;

    if (keylen > 0 && key) {
        memset(buf, 0, 128);
        memcpy(buf, key, (size_t)keylen);
        buflen = 128;
    }

    int pos = 0;
    while (pos < inlen) {
        if (buflen == 128) {
            t0 += 128;
            if (t0 < 128) t1++;
            blake2b_compress(h, buf, t0, t1, 0);
            buflen = 0;
        }
        int take = 128 - buflen;
        if (take > inlen - pos) take = inlen - pos;
        if (in) memcpy(buf + buflen, in + pos, (size_t)take);
        buflen += take;
        pos += take;
    }

    t0 += (uint64_t)buflen;
    if (t0 < (uint64_t)buflen) t1++;
    memset(buf + buflen, 0, (size_t)(128 - buflen));
    blake2b_compress(h, buf, t0, t1, 1);

    uint8_t full[64];
    for (int i = 0; i < 8; i++) {
        for (int b = 0; b < 8; b++) full[i * 8 + b] = (uint8_t)(h[i] >> (b * 8));
    }
    memcpy(out, full, (size_t)outlen);
}

__attribute__((visibility("default")))
void calcB2b(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src) {
    blake2b_hash(dst, dstSize, src, srcSize, NULL, 0);
}

__attribute__((visibility("default")))
void calcB2b_k(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src, int32_t keyLen, const uint8_t* key) {
    blake2b_hash(dst, dstSize, src, srcSize, key, keyLen);
}

/* =========================== AES-128 / AES-256 =========================== */

static const uint8_t sbox[256] = {
    0x63,0x7c,0x77,0x7b,0xf2,0x6b,0x6f,0xc5,0x30,0x01,0x67,0x2b,0xfe,0xd7,0xab,0x76,
    0xca,0x82,0xc9,0x7d,0xfa,0x59,0x47,0xf0,0xad,0xd4,0xa2,0xaf,0x9c,0xa4,0x72,0xc0,
    0xb7,0xfd,0x93,0x26,0x36,0x3f,0xf7,0xcc,0x34,0xa5,0xe5,0xf1,0x71,0xd8,0x31,0x15,
    0x04,0xc7,0x23,0xc3,0x18,0x96,0x05,0x9a,0x07,0x12,0x80,0xe2,0xeb,0x27,0xb2,0x75,
    0x09,0x83,0x2c,0x1a,0x1b,0x6e,0x5a,0xa0,0x52,0x3b,0xd6,0xb3,0x29,0xe3,0x2f,0x84,
    0x53,0xd1,0x00,0xed,0x20,0xfc,0xb1,0x5b,0x6a,0xcb,0xbe,0x39,0x4a,0x4c,0x58,0xcf,
    0xd0,0xef,0xaa,0xfb,0x43,0x4d,0x33,0x85,0x45,0xf9,0x02,0x7f,0x50,0x3c,0x9f,0xa8,
    0x51,0xa3,0x40,0x8f,0x92,0x9d,0x38,0xf5,0xbc,0xb6,0xda,0x21,0x10,0xff,0xf3,0xd2,
    0xcd,0x0c,0x13,0xec,0x5f,0x97,0x44,0x17,0xc4,0xa7,0x7e,0x3d,0x64,0x5d,0x19,0x73,
    0x60,0x81,0x4f,0xdc,0x22,0x2a,0x90,0x88,0x46,0xee,0xb8,0x14,0xde,0x5e,0x0b,0xdb,
    0xe0,0x32,0x3a,0x0a,0x49,0x06,0x24,0x5c,0xc2,0xd3,0xac,0x62,0x91,0x95,0xe4,0x79,
    0xe7,0xc8,0x37,0x6d,0x8d,0xd5,0x4e,0xa9,0x6c,0x56,0xf4,0xea,0x65,0x7a,0xae,0x08,
    0xba,0x78,0x25,0x2e,0x1c,0xa6,0xb4,0xc6,0xe8,0xdd,0x74,0x1f,0x4b,0xbd,0x8b,0x8a,
    0x70,0x3e,0xb5,0x66,0x48,0x03,0xf6,0x0e,0x61,0x35,0x57,0xb9,0x86,0xc1,0x1d,0x9e,
    0xe1,0xf8,0x98,0x11,0x69,0xd9,0x8e,0x94,0x9b,0x1e,0x87,0xe9,0xce,0x55,0x28,0xdf,
    0x8c,0xa1,0x89,0x0d,0xbf,0xe6,0x42,0x68,0x41,0x99,0x2d,0x0f,0xb0,0x54,0xbb,0x16
};

static const uint8_t rsbox[256] = {
    0x52,0x09,0x6a,0xd5,0x30,0x36,0xa5,0x38,0xbf,0x40,0xa3,0x9e,0x81,0xf3,0xd7,0xfb,
    0x7c,0xe3,0x39,0x82,0x9b,0x2f,0xff,0x87,0x34,0x8e,0x43,0x44,0xc4,0xde,0xe9,0xcb,
    0x54,0x7b,0x94,0x32,0xa6,0xc2,0x23,0x3d,0xee,0x4c,0x95,0x0b,0x42,0xfa,0xc3,0x4e,
    0x08,0x2e,0xa1,0x66,0x28,0xd9,0x24,0xb2,0x76,0x5b,0xa2,0x49,0x6d,0x8b,0xd1,0x25,
    0x72,0xf8,0xf6,0x64,0x86,0x68,0x98,0x16,0xd4,0xa4,0x5c,0xcc,0x5d,0x65,0xb6,0x92,
    0x6c,0x70,0x48,0x50,0xfd,0xed,0xb9,0xda,0x5e,0x15,0x46,0x57,0xa7,0x8d,0x9d,0x84,
    0x90,0xd8,0xab,0x00,0x8c,0xbc,0xd3,0x0a,0xf7,0xe4,0x58,0x05,0xb8,0xb3,0x45,0x06,
    0xd0,0x2c,0x1e,0x8f,0xca,0x3f,0x0f,0x02,0xc1,0xaf,0xbd,0x03,0x01,0x13,0x8a,0x6b,
    0x3a,0x91,0x11,0x41,0x4f,0x67,0xdc,0xea,0x97,0xf2,0xcf,0xce,0xf0,0xb4,0xe6,0x73,
    0x96,0xac,0x74,0x22,0xe7,0xad,0x35,0x85,0xe2,0xf9,0x37,0xe8,0x1c,0x75,0xdf,0x6e,
    0x47,0xf1,0x1a,0x71,0x1d,0x29,0xc5,0x89,0x6f,0xb7,0x62,0x0e,0xaa,0x18,0xbe,0x1b,
    0xfc,0x56,0x3e,0x4b,0xc6,0xd2,0x79,0x20,0x9a,0xdb,0xc0,0xfe,0x78,0xcd,0x5a,0xf4,
    0x1f,0xdd,0xa8,0x33,0x88,0x07,0xc7,0x31,0xb1,0x12,0x10,0x59,0x27,0x80,0xec,0x5f,
    0x60,0x51,0x7f,0xa9,0x19,0xb5,0x4a,0x0d,0x2d,0xe5,0x7a,0x9f,0x93,0xc9,0x9c,0xef,
    0xa0,0xe0,0x3b,0x4d,0xae,0x2a,0xf5,0xb0,0xc8,0xeb,0xbb,0x3c,0x83,0x53,0x99,0x61,
    0x17,0x2b,0x04,0x7e,0xba,0x77,0xd6,0x26,0xe1,0x69,0x14,0x63,0x55,0x21,0x0c,0x7d
};

static const uint8_t rcon[11] = {0x00,0x01,0x02,0x04,0x08,0x10,0x20,0x40,0x80,0x1b,0x36};

static inline uint8_t xtime(uint8_t x) { return (uint8_t)((x << 1) ^ (((x >> 7) & 1) * 0x1b)); }
static inline uint8_t mul(uint8_t a, uint8_t b) {
    uint8_t r = 0;
    for (int i = 0; i < 8; i++) { if (b & 1) r ^= a; a = xtime(a); b >>= 1; }
    return r;
}

static void aes_expand_key(uint8_t* rk, const uint8_t* key, int nk, int nr) {
    memcpy(rk, key, (size_t)(nk * 4));
    int total_words = 4 * (nr + 1);
    for (int i = nk; i < total_words; i++) {
        uint8_t t[4];
        memcpy(t, rk + (i - 1) * 4, 4);
        if (i % nk == 0) {
            uint8_t tmp = t[0];
            t[0] = sbox[t[1]] ^ rcon[i / nk];
            t[1] = sbox[t[2]];
            t[2] = sbox[t[3]];
            t[3] = sbox[tmp];
        } else if (nk > 6 && (i % nk == 4)) {
            for (int j = 0; j < 4; j++) t[j] = sbox[t[j]];
        }
        for (int j = 0; j < 4; j++) rk[i * 4 + j] = rk[(i - nk) * 4 + j] ^ t[j];
    }
}

static void aes_add_rk(uint8_t s[16], const uint8_t* rk) {
    for (int i = 0; i < 16; i++) s[i] ^= rk[i];
}

static void aes_encrypt_block(uint8_t s[16], const uint8_t* rk, int nr) {
    aes_add_rk(s, rk);
    for (int r = 1; r <= nr; r++) {
        for (int i = 0; i < 16; i++) s[i] = sbox[s[i]];
        uint8_t t;
        t = s[1]; s[1] = s[5]; s[5] = s[9]; s[9] = s[13]; s[13] = t;
        t = s[2]; s[2] = s[10]; s[10] = t; t = s[6]; s[6] = s[14]; s[14] = t;
        t = s[15]; s[15] = s[11]; s[11] = s[7]; s[7] = s[3]; s[3] = t;
        if (r < nr) {
            for (int c = 0; c < 4; c++) {
                uint8_t* col = s + c * 4;
                uint8_t a0 = col[0], a1 = col[1], a2 = col[2], a3 = col[3];
                uint8_t tmp = a0 ^ a1 ^ a2 ^ a3;
                col[0] ^= tmp ^ xtime(a0 ^ a1);
                col[1] ^= tmp ^ xtime(a1 ^ a2);
                col[2] ^= tmp ^ xtime(a2 ^ a3);
                col[3] ^= tmp ^ xtime(a3 ^ a0);
            }
        }
        aes_add_rk(s, rk + r * 16);
    }
}

static void aes_decrypt_block(uint8_t s[16], const uint8_t* rk, int nr) {
    aes_add_rk(s, rk + nr * 16);
    for (int r = nr - 1; r >= 0; r--) {
        uint8_t t;
        t = s[13]; s[13] = s[9]; s[9] = s[5]; s[5] = s[1]; s[1] = t;
        t = s[2]; s[2] = s[10]; s[10] = t; t = s[6]; s[6] = s[14]; s[14] = t;
        t = s[3]; s[3] = s[7]; s[7] = s[11]; s[11] = s[15]; s[15] = t;
        for (int i = 0; i < 16; i++) s[i] = rsbox[s[i]];
        aes_add_rk(s, rk + r * 16);
        if (r > 0) {
            for (int c = 0; c < 4; c++) {
                uint8_t* col = s + c * 4;
                uint8_t a0 = col[0], a1 = col[1], a2 = col[2], a3 = col[3];
                col[0] = mul(a0,0x0e)^mul(a1,0x0b)^mul(a2,0x0d)^mul(a3,0x09);
                col[1] = mul(a0,0x09)^mul(a1,0x0e)^mul(a2,0x0b)^mul(a3,0x0d);
                col[2] = mul(a0,0x0d)^mul(a1,0x09)^mul(a2,0x0e)^mul(a3,0x0b);
                col[3] = mul(a0,0x0b)^mul(a1,0x0d)^mul(a2,0x09)^mul(a3,0x0e);
            }
        }
    }
}

static void aes_cbc_enc(uint8_t* dst, const uint8_t* src, int len, const uint8_t* rk, int nr, const uint8_t* iv) {
    uint8_t chain[16];
    memcpy(chain, iv, 16);
    for (int off = 0; off + 16 <= len; off += 16) {
        uint8_t blk[16];
        for (int i = 0; i < 16; i++) blk[i] = src[off + i] ^ chain[i];
        aes_encrypt_block(blk, rk, nr);
        memcpy(dst + off, blk, 16);
        memcpy(chain, blk, 16);
    }
}

static void aes_cbc_dec(uint8_t* dst, const uint8_t* src, int len, const uint8_t* rk, int nr, const uint8_t* iv) {
    uint8_t chain[16];
    memcpy(chain, iv, 16);
    for (int off = 0; off + 16 <= len; off += 16) {
        uint8_t ct[16], blk[16];
        memcpy(ct, src + off, 16);
        memcpy(blk, ct, 16);
        aes_decrypt_block(blk, rk, nr);
        for (int i = 0; i < 16; i++) dst[off + i] = blk[i] ^ chain[i];
        memcpy(chain, ct, 16);
    }
}

__attribute__((visibility("default")))
void keyExpansionAES128(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src) {
    if (!dst || !src || dstSize < 176 || srcSize < 16) return;
    aes_expand_key(dst, src, 4, 10);
}

__attribute__((visibility("default")))
void keyInvExpansionAES128(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src) {
    if (!dst || !src || dstSize < 176 || srcSize < 16) return;
    aes_expand_key(dst, src, 4, 10);
}

__attribute__((visibility("default")))
void encryptAES128(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src,
                   int32_t keySize, const uint8_t* key, int32_t ivSize, const uint8_t* iv) {
    (void)dstSize; (void)keySize; (void)ivSize;
    if (!dst || !src || !key || !iv) return;
    aes_cbc_enc(dst, src, srcSize, key, 10, iv);
}

__attribute__((visibility("default")))
void decryptAES128(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src,
                   int32_t keySize, const uint8_t* key, int32_t ivSize, const uint8_t* iv) {
    (void)dstSize; (void)keySize; (void)ivSize;
    if (!dst || !src || !key || !iv) return;
    aes_cbc_dec(dst, src, srcSize, key, 10, iv);
}

__attribute__((visibility("default")))
void keyExpansionAES(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src) {
    if (!dst || !src || dstSize < 240) return;
    if (srcSize >= 32) aes_expand_key(dst, src, 8, 14);
    else if (srcSize >= 16) aes_expand_key(dst, src, 4, 10);
}

__attribute__((visibility("default")))
void keyInvExpansionAES(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src) {
    if (!dst || !src || dstSize < 240) return;
    if (srcSize >= 32) aes_expand_key(dst, src, 8, 14);
    else if (srcSize >= 16) aes_expand_key(dst, src, 4, 10);
}

__attribute__((visibility("default")))
void encryptAES(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src,
                int32_t keySize, const uint8_t* key, int32_t ivSize, const uint8_t* iv) {
    (void)dstSize; (void)ivSize;
    if (!dst || !src || !key || !iv) return;
    int nr = (keySize >= 240) ? 14 : 10;
    aes_cbc_enc(dst, src, srcSize, key, nr, iv);
}

__attribute__((visibility("default")))
void decryptAES(int32_t dstSize, uint8_t* dst, int32_t srcSize, const uint8_t* src,
                int32_t keySize, const uint8_t* key, int32_t ivSize, const uint8_t* iv) {
    (void)dstSize; (void)ivSize;
    if (!dst || !src || !key || !iv) return;
    int nr = (keySize >= 240) ? 14 : 10;
    aes_cbc_dec(dst, src, srcSize, key, nr, iv);
}
