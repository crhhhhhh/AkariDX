#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>
#include <unistd.h>
#include <errno.h>
#include <fcntl.h>
#include <sys/socket.h>
#include <netinet/in.h>
#include <arpa/inet.h>

/* ============================================================================
 * POSIX non-blocking HTTP client implementing MU3.LibHTTP ABI for Android
 * Note: CharSet.Unicode in Mono on Android passes UTF-16LE (uint16_t*) strings!
 * ============================================================================ */

enum {
    State_Connect = 0,
    State_RequestWrite = 1,
    State_ResponseRead = 2,
    State_Finish = 3,
    State_Clean = 4,
    State_Close = 5,
    State_Error = 6
};

typedef struct {
    int in_use;
    int sock;
    int state;
    int last_error;
    int http_status;
    uint32_t ipv4;
    uint16_t port;
    int method;
    char host[256];
    char path[512];
    char headers[2048];
    uint8_t* req_buf;
    int req_len;
    int req_sent;
    uint8_t* resp_buf;
    int resp_len;
    int resp_cap;
    int header_end;
} HttpConn;

#define MAX_CONNS 64
typedef struct {
    HttpConn conns[MAX_CONNS];
} HttpCtx;

static void utf16_to_ascii(const uint16_t* src, int len, char* dst, int cap) {
    if (!dst || cap <= 0) return;
    if (!src || len <= 0) { dst[0] = 0; return; }
    int n = (len < cap - 1) ? len : (cap - 1);
    for (int i = 0; i < n; i++) {
        uint16_t c = src[i];
        if (c == 0) { n = i; break; }
        dst[i] = (c < 128) ? (char)c : '?';
    }
    dst[n] = 0;
}

static void ascii_to_utf16(const char* src, uint16_t* dst, int cap) {
    if (!dst || cap <= 0) return;
    int i = 0;
    while (src && src[i] && i < cap - 1) {
        dst[i] = (uint8_t)src[i];
        i++;
    }
    dst[i] = 0;
}

static HttpConn* get_conn(void* context, int handle) {
    if (!context || handle < 0 || handle >= MAX_CONNS) return NULL;
    HttpCtx* ctx = (HttpCtx*)context;
    if (!ctx->conns[handle].in_use) return NULL;
    return &ctx->conns[handle];
}

__attribute__((visibility("default")))
void* HTTP_Initialize(int importCerts) {
    (void)importCerts;
    return calloc(1, sizeof(HttpCtx));
}

__attribute__((visibility("default")))
void HTTP_terminate(void* context) {
    if (!context) return;
    HttpCtx* ctx = (HttpCtx*)context;
    for (int i = 0; i < MAX_CONNS; i++) {
        if (ctx->conns[i].in_use) {
            if (ctx->conns[i].sock >= 0) close(ctx->conns[i].sock);
            free(ctx->conns[i].req_buf);
            free(ctx->conns[i].resp_buf);
        }
    }
    free(ctx);
}

static int alloc_conn(void* context, uint32_t ipv4, uint16_t port, const char* host, int method, const uint16_t* path, int pathLen) {
    if (!context) return -1;
    HttpCtx* ctx = (HttpCtx*)context;
    for (int i = 0; i < MAX_CONNS; i++) {
        if (!ctx->conns[i].in_use) {
            HttpConn* c = &ctx->conns[i];
            memset(c, 0, sizeof(*c));
            c->in_use = 1;
            c->sock = -1;
            c->state = State_Connect;
            c->ipv4 = ipv4;
            c->port = port;
            c->method = method;
            if (host) strncpy(c->host, host, sizeof(c->host) - 1);
            utf16_to_ascii(path, pathLen, c->path, sizeof(c->path));
            return i;
        }
    }
    return -1;
}

__attribute__((visibility("default")))
int HTTP_createTCP(void* context, uint32_t ipv4, uint16_t port, int method, int pathLength, const uint16_t* path) {
    return alloc_conn(context, ipv4, port, NULL, method, path, pathLength);
}

__attribute__((visibility("default")))
int HTTP_createTLS(void* context, uint32_t ipv4, uint16_t port, int hostLength, const uint16_t* host, int method, int pathLength, const uint16_t* path) {
    char hbuf[256];
    utf16_to_ascii(host, hostLength, hbuf, sizeof(hbuf));
    return alloc_conn(context, ipv4, port, hbuf, method, path, pathLength);
}

__attribute__((visibility("default")))
void HTTP_cancelBuild(void* context, int handle) { (void)context; (void)handle; }

__attribute__((visibility("default")))
void HTTP_destroy(void* context, int handle) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return;
    if (c->sock >= 0) close(c->sock);
    free(c->req_buf);
    free(c->resp_buf);
    memset(c, 0, sizeof(*c));
}

__attribute__((visibility("default")))
void HTTP_addHeader(void* context, int handle, int keyLen, const uint16_t* key, int valLen, const uint16_t* val) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return;
    char k[128], v[512];
    utf16_to_ascii(key, keyLen, k, sizeof(k));
    utf16_to_ascii(val, valLen, v, sizeof(v));
    size_t cur = strlen(c->headers);
    snprintf(c->headers + cur, sizeof(c->headers) - cur, "%s: %s\r\n", k, v);
}

__attribute__((visibility("default")))
void HTTP_addHeader_int(void* context, int handle, int keyLen, const uint16_t* key, int val) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return;
    char k[128];
    utf16_to_ascii(key, keyLen, k, sizeof(k));
    size_t cur = strlen(c->headers);
    snprintf(c->headers + cur, sizeof(c->headers) - cur, "%s: %d\r\n", k, val);
}

__attribute__((visibility("default")))
int HTTP_buildRequest(void* context, int handle, int size, const uint8_t* data) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return -1;
    const char* mstr = (c->method == 1) ? "GET" : (c->method == 2) ? "HEAD" : "POST";
    char head[4096];
    int hlen = snprintf(head, sizeof(head), "%s %s HTTP/1.1\r\n%sConnection: close\r\n\r\n",
                        mstr, c->path[0] ? c->path : "/", c->headers);
    int total = hlen + (size > 0 ? size : 0);
    free(c->req_buf);
    c->req_buf = (uint8_t*)malloc((size_t)total);
    memcpy(c->req_buf, head, (size_t)hlen);
    if (size > 0 && data) memcpy(c->req_buf + hlen, data, (size_t)size);
    c->req_len = total;
    c->req_sent = 0;

    int s = socket(AF_INET, SOCK_STREAM, 0);
    if (s < 0) { c->state = State_Error; c->last_error = 90001; return -1; }
    int flags = fcntl(s, F_GETFL, 0);
    fcntl(s, F_SETFL, flags | O_NONBLOCK);
    struct sockaddr_in addr;
    memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET;
    addr.sin_port = htons(c->port);
    addr.sin_addr.s_addr = c->ipv4;
    int rc = connect(s, (struct sockaddr*)&addr, sizeof(addr));
    if (rc < 0 && errno != EINPROGRESS) {
        close(s);
        c->state = State_Error;
        c->last_error = 10060;
        return -1;
    }
    c->sock = s;
    c->state = (rc == 0) ? State_RequestWrite : State_Connect;
    return 0;
}

__attribute__((visibility("default")))
int HTTP_procSocket(void* context, int handle) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return State_Error;
    if (c->state == State_Connect) {
        int err = 0;
        socklen_t len = sizeof(err);
        if (getsockopt(c->sock, SOL_SOCKET, SO_ERROR, &err, &len) == 0 && err == 0) {
            c->state = State_RequestWrite;
        } else if (err != 0 && err != EINPROGRESS) {
            c->state = State_Error;
            c->last_error = 10060;
        }
    }
    if (c->state == State_RequestWrite) {
        while (c->req_sent < c->req_len) {
            ssize_t n = send(c->sock, c->req_buf + c->req_sent, (size_t)(c->req_len - c->req_sent), MSG_NOSIGNAL);
            if (n > 0) c->req_sent += (int)n;
            else if (n < 0 && (errno == EAGAIN || errno == EWOULDBLOCK)) break;
            else { c->state = State_Error; c->last_error = 90001; break; }
        }
        if (c->req_sent >= c->req_len && c->state == State_RequestWrite) {
            c->state = State_ResponseRead;
        }
    }
    if (c->state == State_ResponseRead) {
        uint8_t tmp[4096];
        for (;;) {
            ssize_t n = recv(c->sock, tmp, sizeof(tmp), 0);
            if (n > 0) {
                if (c->resp_len + (int)n + 1 > c->resp_cap) {
                    int ncap = (c->resp_cap == 0) ? 8192 : c->resp_cap * 2;
                    while (ncap < c->resp_len + (int)n + 1) ncap *= 2;
                    c->resp_buf = (uint8_t*)realloc(c->resp_buf, (size_t)ncap);
                    c->resp_cap = ncap;
                }
                memcpy(c->resp_buf + c->resp_len, tmp, (size_t)n);
                c->resp_len += (int)n;
                c->resp_buf[c->resp_len] = 0;
            } else if (n == 0) {
                // Parse status & header end
                c->http_status = 200;
                c->header_end = 0;
                if (c->resp_buf) {
                    sscanf((const char*)c->resp_buf, "HTTP/%*d.%*d %d", &c->http_status);
                    const char* sep = strstr((const char*)c->resp_buf, "\r\n\r\n");
                    if (sep) c->header_end = (int)(sep - (const char*)c->resp_buf) + 4;
                }
                close(c->sock);
                c->sock = -1;
                c->state = State_Finish;
                break;
            } else {
                if (errno == EAGAIN || errno == EWOULDBLOCK) break;
                c->state = State_Error;
                c->last_error = 90001;
                break;
            }
        }
    }
    return c->state;
}

__attribute__((visibility("default")))
int HTTP_getState(void* context, int handle) {
    HttpConn* c = get_conn(context, handle);
    return c ? c->state : State_Error;
}

__attribute__((visibility("default")))
void HTTP_setState(void* context, int handle, int state) {
    HttpConn* c = get_conn(context, handle);
    if (c) c->state = state;
}

__attribute__((visibility("default")))
int HTTP_getLastError(void* context, int handle) {
    HttpConn* c = get_conn(context, handle);
    return c ? c->last_error : 90001;
}

__attribute__((visibility("default")))
int HTTP_getStatus(void* context, int handle) {
    HttpConn* c = get_conn(context, handle);
    return c ? c->http_status : 0;
}

__attribute__((visibility("default")))
int HTTP_getResultSize(void* context, int handle) {
    HttpConn* c = get_conn(context, handle);
    if (!c || !c->resp_buf) return 0;
    int body = c->resp_len - c->header_end;
    return body > 0 ? body : 0;
}

__attribute__((visibility("default")))
void HTTP_getResult(void* context, int handle, int* httpStatus, int size, uint8_t* data) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return;
    if (httpStatus) *httpStatus = c->http_status;
    int body = c->resp_len - c->header_end;
    if (body > size) body = size;
    if (data && c->resp_buf && body > 0) memcpy(data, c->resp_buf + c->header_end, (size_t)body);
}

static int find_header(HttpConn* c, const char* key, char* out, int outCap) {
    if (!c || !c->resp_buf || c->header_end <= 0) return 0;
    size_t klen = strlen(key);
    const char* p = (const char*)c->resp_buf;
    const char* end = p + c->header_end;
    while (p < end) {
        const char* nl = strstr(p, "\r\n");
        if (!nl || nl > end) break;
        if ((size_t)(nl - p) > klen + 1 && strncasecmp(p, key, klen) == 0 && p[klen] == ':') {
            const char* v = p + klen + 1;
            while (v < nl && (*v == ' ' || *v == '\t')) v++;
            int vlen = (int)(nl - v);
            if (out && outCap > 0) {
                int cp = vlen < outCap - 1 ? vlen : outCap - 1;
                memcpy(out, v, (size_t)cp);
                out[cp] = 0;
            }
            return 1;
        }
        p = nl + 2;
    }
    return 0;
}

__attribute__((visibility("default")))
int HTTP_existField(void* context, int handle, int keyLen, const uint16_t* key) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return 0;
    char k[128];
    utf16_to_ascii(key, keyLen, k, sizeof(k));
    return find_header(c, k, NULL, 0);
}

__attribute__((visibility("default")))
int HTTP_getField(void* context, int handle, int keyLen, const uint16_t* key, int valLen, uint16_t* val) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return 0;
    char k[128], v[512];
    utf16_to_ascii(key, keyLen, k, sizeof(k));
    if (!find_header(c, k, v, sizeof(v))) return 0;
    ascii_to_utf16(v, val, valLen);
    return (int)strlen(v);
}

__attribute__((visibility("default")))
void HTTP_abort(void* context, int handle) {
    HttpConn* c = get_conn(context, handle);
    if (!c) return;
    if (c->sock >= 0) { close(c->sock); c->sock = -1; }
    c->state = State_Error;
    c->last_error = 90000;
}

__attribute__((visibility("default")))
void HTTP_getTLS_Version(int* major, int* minor, void* context, int handle) {
    (void)context; (void)handle;
    if (major) *major = 1;
    if (minor) *minor = 2;
}

__attribute__((visibility("default")))
uint64_t HTTP_getTotalAllocated(void) { return 0; }

__attribute__((visibility("default")))
uint64_t HTTP_getTotalFreed(void) { return 0; }
