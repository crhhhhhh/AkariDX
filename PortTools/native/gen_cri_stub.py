"""
Generate cri_ware_unity.c and cri_mana_vpx.c exporting every CRIWARE P/Invoke
entry point required by Ongeki's Assembly-CSharp-firstpass.dll & Assembly-CSharp.dll.
Includes a real monotonic playback clock so rhythm gameplay syncs smoothly even
before full HCA audio decoding is attached.
"""
import os

PINVOKES_FILE = os.environ.get('CRI_PINVOKES_FILE', os.path.join(os.path.dirname(os.path.abspath(__file__)), 'cri_pinvokes.txt'))
OUT_DIR = os.path.dirname(os.path.abspath(__file__))

CUSTOM_FUNCS = {
    'CRIWARE3F266E57': '''
__attribute__((visibility("default")))
int32_t CRIWARE3F266E57(void) { return 1; } /* IsLibraryInitialized */
''',
    'criAtomEx_RegisterAcfFile': '''
__attribute__((visibility("default")))
int32_t criAtomEx_RegisterAcfFile(void* binder, const char* path, void* work, int32_t workSize) {
    (void)binder; (void)path; (void)work; (void)workSize;
    return 1;
}
''',
    'criAtomExAcb_LoadAcbFile': '''
__attribute__((visibility("default")))
void* criAtomExAcb_LoadAcbFile(void* acb_binder, const char* acb_path, void* awb_binder, const char* awb_path, void* work, int32_t work_size) {
    (void)acb_binder; (void)acb_path; (void)awb_binder; (void)awb_path; (void)work; (void)work_size;
    return alloc_acb_handle(acb_path, awb_path);
}
''',
    'criAtomExAcb_LoadAcbData': '''
__attribute__((visibility("default")))
void* criAtomExAcb_LoadAcbData(const void* acb_data, int32_t acb_size, void* awb_binder, const char* awb_path, void* work, int32_t work_size) {
    (void)acb_data; (void)acb_size; (void)awb_binder; (void)awb_path; (void)work; (void)work_size;
    return alloc_acb_handle("mem", awb_path);
}
''',
    'criAtomExPlayer_Create': '''
__attribute__((visibility("default")))
void* criAtomExPlayer_Create(const void* config, void* work, int32_t work_size) {
    (void)config; (void)work; (void)work_size;
    return alloc_player();
}
''',
    'criAtomExPlayer_Destroy': '''
__attribute__((visibility("default")))
void criAtomExPlayer_Destroy(void* player) { free_player(player); }
''',
    'criAtomExPlayer_SetStartTime': '''
__attribute__((visibility("default")))
void criAtomExPlayer_SetStartTime(void* player, int64_t start_time_ms) {
    FakePlayer* p = (FakePlayer*)player;
    if (p) p->start_time_ms = start_time_ms;
}
''',
    'criAtomExPlayer_Start': '''
__attribute__((visibility("default")))
uint32_t criAtomExPlayer_Start(void* player) { return start_player((FakePlayer*)player, 2); }
''',
    'criAtomExPlayer_Prepare': '''
__attribute__((visibility("default")))
uint32_t criAtomExPlayer_Prepare(void* player) { return start_player((FakePlayer*)player, 1); }
''',
    'criAtomExPlayer_Stop': '''
__attribute__((visibility("default")))
void criAtomExPlayer_Stop(void* player) { stop_player((FakePlayer*)player); }
''',
    'criAtomExPlayer_StopWithoutReleaseTime': '''
__attribute__((visibility("default")))
void criAtomExPlayer_StopWithoutReleaseTime(void* player) { stop_player((FakePlayer*)player); }
''',
    'criAtomExPlayer_GetStatus': '''
__attribute__((visibility("default")))
int32_t criAtomExPlayer_GetStatus(void* player) {
    FakePlayer* p = (FakePlayer*)player;
    return p ? p->status : 0;
}
''',
    'criAtomExPlayer_GetTime': '''
__attribute__((visibility("default")))
int64_t criAtomExPlayer_GetTime(void* player) {
    FakePlayer* p = (FakePlayer*)player;
    if (!p || p->status == 0) return 0;
    return (now_ms() - p->begin_clock_ms) + p->start_time_ms;
}
''',
    'criAtomExPlayback_Stop': '''
__attribute__((visibility("default")))
void criAtomExPlayback_Stop(uint32_t id) { stop_playback(id); }
''',
    'criAtomExPlayback_StopWithoutReleaseTime': '''
__attribute__((visibility("default")))
void criAtomExPlayback_StopWithoutReleaseTime(uint32_t id) { stop_playback(id); }
''',
    'criAtomExPlayback_GetStatus': '''
__attribute__((visibility("default")))
int32_t criAtomExPlayback_GetStatus(uint32_t id) { return get_playback_status(id); }
''',
    'criAtomExPlayback_GetTime': '''
__attribute__((visibility("default")))
int64_t criAtomExPlayback_GetTime(uint32_t id) { return get_playback_time(id); }
''',
    'criAtomExPlayback_GetTimeSyncedWithAudio': '''
__attribute__((visibility("default")))
int64_t criAtomExPlayback_GetTimeSyncedWithAudio(uint32_t id) { return get_playback_time(id); }
''',
}

HEADER_CRI_WARE = r'''#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

static int64_t now_ms(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (int64_t)ts.tv_sec * 1000LL + (int64_t)(ts.tv_nsec / 1000000LL);
}

typedef struct {
    int32_t status; /* 0=Stop, 1=Prep, 2=Playing, 3=PlayEnd, 4=Error */
    int64_t start_time_ms;
    int64_t begin_clock_ms;
    uint32_t last_pb_id;
} FakePlayer;

typedef struct {
    uint32_t id;
    int32_t status; /* 1=Prep, 2=Playing, 3=Removed */
    int64_t start_time_ms;
    int64_t begin_clock_ms;
} FakePlayback;

#define MAX_PB 256
static FakePlayback g_pbs[MAX_PB];
static uint32_t g_next_pb_id = 1;
static uintptr_t g_next_acb_id = 0x1000;

static void* alloc_acb_handle(const char* acb, const char* awb) {
    (void)acb; (void)awb;
    return (void*)(g_next_acb_id += 0x10);
}

static void* alloc_player(void) {
    return calloc(1, sizeof(FakePlayer));
}

static void free_player(void* p) {
    free(p);
}

static uint32_t start_player(FakePlayer* p, int32_t st) {
    uint32_t id = g_next_pb_id++;
    if (id == 0 || id == 0xFFFFFFFFu) { id = 1; g_next_pb_id = 2; }
    int64_t t = now_ms();
    int64_t offset = p ? p->start_time_ms : 0;
    if (p) {
        p->status = st;
        p->begin_clock_ms = t;
        p->last_pb_id = id;
    }
    FakePlayback* slot = &g_pbs[id % MAX_PB];
    slot->id = id;
    slot->status = st;
    slot->start_time_ms = offset;
    slot->begin_clock_ms = t;
    return id;
}

static void stop_player(FakePlayer* p) {
    if (!p) return;
    p->status = 0;
    FakePlayback* slot = &g_pbs[p->last_pb_id % MAX_PB];
    if (slot->id == p->last_pb_id) slot->status = 3;
}

static void stop_playback(uint32_t id) {
    FakePlayback* slot = &g_pbs[id % MAX_PB];
    if (slot->id == id) slot->status = 3;
}

static int32_t get_playback_status(uint32_t id) {
    FakePlayback* slot = &g_pbs[id % MAX_PB];
    if (slot->id == id) return slot->status;
    return 3; /* Removed */
}

static int64_t get_playback_time(uint32_t id) {
    FakePlayback* slot = &g_pbs[id % MAX_PB];
    if (slot->id == id && slot->status == 2) {
        return (now_ms() - slot->begin_clock_ms) + slot->start_time_ms;
    }
    return 0;
}
'''

def map_ret(ret_type: str) -> tuple[str, str]:
    if ret_type == 'System.Void': return 'void', ''
    if ret_type in ('System.Single',): return 'float', '0.0f'
    if ret_type in ('System.Double',): return 'double', '0.0'
    if ret_type in ('System.Int64', 'System.UInt64'): return 'int64_t', '0'
    if ret_type == 'System.IntPtr': return 'void*', '(void*)0'
    return 'int32_t', '0'

def main():
    by_mod = {'cri_ware_unity': {}, 'cri_mana_vpx': {}}
    with open(PINVOKES_FILE, encoding='utf-8') as f:
        for line in f:
            line = line.strip()
            if not line: continue
            mod, ep, ret, owner, params = (line.split('|') + ['']*5)[:5]
            if mod in by_mod and ep not in by_mod[mod]:
                by_mod[mod][ep] = ret

    for mod, funcs in by_mod.items():
        out_path = os.path.join(OUT_DIR, f'{mod}.c')
        with open(out_path, 'w', encoding='utf-8') as out:
            if mod == 'cri_ware_unity':
                out.write(HEADER_CRI_WARE)
            else:
                out.write('#include <stdint.h>\n')
            for ep, ret in sorted(funcs.items()):
                if ep in CUSTOM_FUNCS:
                    out.write(CUSTOM_FUNCS[ep])
                    continue
                ctype, defval = map_ret(ret)
                # Return non-null dummy pointer for Create/Alloc functions to avoid NRE
                if ctype == 'void*' and ('Create' in ep or 'Alloc' in ep or 'GetInterface' in ep):
                    defval = '(void*)0x1'
                elif ctype == 'int32_t' and ('IsInitialized' in ep or 'Exists' in ep):
                    defval = '1'
                if ctype == 'void':
                    out.write(f'__attribute__((visibility("default"))) void {ep}(void) {{}}\n')
                else:
                    out.write(f'__attribute__((visibility("default"))) {ctype} {ep}(void) {{ return {defval}; }}\n')
        print(f'Generated {out_path} ({len(funcs)} exports)')

if __name__ == '__main__':
    main()
