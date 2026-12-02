#include <stdint.h>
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
__attribute__((visibility("default"))) int32_t CRIWARE04B3A4F8(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE08B3B694(void) {}
__attribute__((visibility("default"))) void CRIWARE096C6782(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE09E7841E(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWARE0CF3A524(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE1692E4D8(void) {}
__attribute__((visibility("default"))) void CRIWARE1A8362EB(void) {}
__attribute__((visibility("default"))) void CRIWARE1AFDC46B(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE20C11B9A(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWARE21520488(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWARE21C5A467(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWARE24719E0F(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE24B8FE60(void) {}
__attribute__((visibility("default"))) void CRIWARE25219A74(void) {}
__attribute__((visibility("default"))) void CRIWARE2521A295(void) {}
__attribute__((visibility("default"))) void* CRIWARE2647B0E8(void) { return (void*)0; }
__attribute__((visibility("default"))) void CRIWARE3466830B(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE3A537A62(void) { return 0; }

__attribute__((visibility("default")))
int32_t CRIWARE3F266E57(void) { return 1; } /* IsLibraryInitialized */
__attribute__((visibility("default"))) void CRIWARE412ABF9D(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE4334E792(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWARE48587738(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE488451A3(void) {}
__attribute__((visibility("default"))) void CRIWARE4909F06A(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE49F2A268(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE4E36730F(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE4EAFEB7C(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE5607FE7A(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE567E547E(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWARE597BC8D5(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE5AEC2F15(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE5BAB5E33(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE5E90CA71(void) {}
__attribute__((visibility("default"))) void CRIWARE5FA753A4(void) {}
__attribute__((visibility("default"))) void CRIWARE5FCB5D7D(void) {}
__attribute__((visibility("default"))) void CRIWARE63277F6F(void) {}
__attribute__((visibility("default"))) void CRIWARE64013CA1(void) {}
__attribute__((visibility("default"))) void CRIWARE64C0F341(void) {}
__attribute__((visibility("default"))) void CRIWARE6872EBF9(void) {}
__attribute__((visibility("default"))) void CRIWARE6ED0E9C8(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE70236B44(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE816059CA(void) {}
__attribute__((visibility("default"))) void CRIWARE8445DC8A(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE85A17F35(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE86280B26(void) {}
__attribute__((visibility("default"))) void CRIWARE88FC8CD0(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE8B4A3952(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE8E5602ED(void) {}
__attribute__((visibility("default"))) void CRIWARE90471FC2(void) {}
__attribute__((visibility("default"))) void CRIWARE90CD2D75(void) {}
__attribute__((visibility("default"))) void CRIWARE9289E5B2(void) {}
__attribute__((visibility("default"))) void CRIWARE9652D27A(void) {}
__attribute__((visibility("default"))) void CRIWARE967C97CC(void) {}
__attribute__((visibility("default"))) int32_t CRIWARE9A240609(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWARE9BD23668(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARE9D9FC302(void) {}
__attribute__((visibility("default"))) void CRIWARE9E7A5F99(void) {}
__attribute__((visibility("default"))) void CRIWARE9E8B8158(void) {}
__attribute__((visibility("default"))) void CRIWAREA00567D1(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREA1C88AE8(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWAREA26BB8B2(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREA28E36F5(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREA3ECA824(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREA488071D(void) {}
__attribute__((visibility("default"))) void CRIWAREA4B00AC3(void) {}
__attribute__((visibility("default"))) void CRIWAREA52DC80F(void) {}
__attribute__((visibility("default"))) void CRIWAREA5BB5FA6(void) {}
__attribute__((visibility("default"))) void CRIWAREA6F66CFB(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREA77B4237(void) { return 0; }
__attribute__((visibility("default"))) void* CRIWAREA85D9DF7(void) { return (void*)0; }
__attribute__((visibility("default"))) void* CRIWAREAA6E64CF(void) { return (void*)0; }
__attribute__((visibility("default"))) void CRIWAREB0E53BA9(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREB2EB8B5F(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREB37DBD37(void) {}
__attribute__((visibility("default"))) int64_t CRIWAREB3D5B710(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWAREB50A1D83(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREB7275AD5(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREB83D23AD(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWAREBB847967(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREBBD8C621(void) {}
__attribute__((visibility("default"))) void CRIWAREBCACA7C0(void) {}
__attribute__((visibility("default"))) void CRIWAREBEE6E504(void) {}
__attribute__((visibility("default"))) void* CRIWAREC6C0C4BE(void) { return (void*)0; }
__attribute__((visibility("default"))) void CRIWAREC7716020(void) {}
__attribute__((visibility("default"))) int32_t CRIWARECA140BA3(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARECB0E14E2(void) {}
__attribute__((visibility("default"))) int32_t CRIWARECF9A6273(void) { return 0; }
__attribute__((visibility("default"))) void CRIWARED125A570(void) {}
__attribute__((visibility("default"))) void CRIWARED1F899CC(void) {}
__attribute__((visibility("default"))) void CRIWARED210699A(void) {}
__attribute__((visibility("default"))) void CRIWARED336541F(void) {}
__attribute__((visibility("default"))) void CRIWARED5BA6462(void) {}
__attribute__((visibility("default"))) void CRIWARED5F9F6BA(void) {}
__attribute__((visibility("default"))) void CRIWARED811A639(void) {}
__attribute__((visibility("default"))) void CRIWARED81F3597(void) {}
__attribute__((visibility("default"))) void CRIWARED8274724(void) {}
__attribute__((visibility("default"))) void CRIWAREDA7020AB(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREDCB9402A(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREDF48E484(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREE0B9EFC2(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREE313321C(void) {}
__attribute__((visibility("default"))) void CRIWAREE3C232C9(void) {}
__attribute__((visibility("default"))) int32_t CRIWAREEF57F36F(void) { return 0; }
__attribute__((visibility("default"))) int32_t CRIWAREF1FC946E(void) { return 0; }
__attribute__((visibility("default"))) void CRIWAREF498208E(void) {}
__attribute__((visibility("default"))) void CRIWAREF7A5FA03(void) {}
__attribute__((visibility("default"))) void* criAtomAuxIn_Create(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomAuxIn_Destroy(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_GetFormat(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_SetBusSendLevelByName(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_SetFormat(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_SetFrequencyRatio(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_SetInputReadStream(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_SetVolume(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_Start(void) {}
__attribute__((visibility("default"))) void criAtomAuxIn_Stop(void) {}
__attribute__((visibility("default"))) void* criAtomEx3dListener_Create(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomEx3dListener_Destroy(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_ResetParameters(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetDirectionFocusLevel(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetDistanceFactor(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetDistanceFocusLevel(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetDopplerMultiplier(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetFocusPoint(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetOrientation(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetPosition(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_SetVelocity(void) {}
__attribute__((visibility("default"))) void criAtomEx3dListener_Update(void) {}
__attribute__((visibility("default"))) void* criAtomEx3dSource_Create(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomEx3dSource_Destroy(void) {}
__attribute__((visibility("default"))) int32_t criAtomEx3dSource_GetAttenuationDistanceSetting(void) { return 0; }
__attribute__((visibility("default"))) void criAtomEx3dSource_ResetParameters(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetAttenuationDistanceSetting(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetConeOrientation(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetConeParameter(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetDopplerFactor(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetInteriorPanField(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetMaxAngleAisacDelta(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetMinMaxAttenuationDistance(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetOrientation(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetPosition(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetVelocity(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_SetVolume(void) {}
__attribute__((visibility("default"))) void criAtomEx3dSource_Update(void) {}
__attribute__((visibility("default"))) void* criAtomExAcbLoader_Create(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomExAcbLoader_Destroy(void) {}
__attribute__((visibility("default"))) int32_t criAtomExAcbLoader_GetStatus(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcbLoader_LoadAcbDataAsync(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcbLoader_LoadAcbFileAsync(void) { return 0; }
__attribute__((visibility("default"))) void* criAtomExAcbLoader_MoveAcbHandle(void) { return (void*)0; }
__attribute__((visibility("default"))) int32_t criAtomExAcbLoader_WaitForCompletion(void) { return 0; }
__attribute__((visibility("default"))) void criAtomExAcb_AttachAwbFile(void) {}
__attribute__((visibility("default"))) void criAtomExAcb_DetachAwbFile(void) {}
__attribute__((visibility("default"))) int32_t criAtomExAcb_ExistsId(void) { return 1; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_ExistsName(void) { return 1; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetAcbInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetBlockIndexById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetBlockIndexByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetCueInfoById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetCueInfoByIndex(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetCueInfoByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetNumCuePlayingCountById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetNumCuePlayingCountByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetNumCues(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetNumUsableAisacControlsById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetNumUsableAisacControlsByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetUsableAisacControlById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetUsableAisacControlByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetWaveformInfoById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcb_GetWaveformInfoByName(void) { return 0; }

__attribute__((visibility("default")))
void* criAtomExAcb_LoadAcbData(const void* acb_data, int32_t acb_size, void* awb_binder, const char* awb_path, void* work, int32_t work_size) {
    (void)acb_data; (void)acb_size; (void)awb_binder; (void)awb_path; (void)work; (void)work_size;
    return alloc_acb_handle("mem", awb_path);
}

__attribute__((visibility("default")))
void* criAtomExAcb_LoadAcbFile(void* acb_binder, const char* acb_path, void* awb_binder, const char* awb_path, void* work, int32_t work_size) {
    (void)acb_binder; (void)acb_path; (void)awb_binder; (void)awb_path; (void)work; (void)work_size;
    return alloc_acb_handle(acb_path, awb_path);
}
__attribute__((visibility("default"))) void criAtomExAcb_Release(void) {}
__attribute__((visibility("default"))) void criAtomExAcb_ResetCueTypeStateById(void) {}
__attribute__((visibility("default"))) void criAtomExAcb_ResetCueTypeStateByName(void) {}
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetAisacControlIdByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetAisacControlInfo(void) { return 0; }
__attribute__((visibility("default"))) void* criAtomExAcf_GetAisacControlNameById(void) { return (void*)0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetCategoryInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetCategoryInfoById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetCategoryInfoByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetDspBusInformation(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetGlobalAisacInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetGlobalAisacInfoByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetNumAisacControls(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetNumBuses(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetNumCategories(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetNumGlobalAisacs(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetNumSelectors(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetSelectorInfoByIndex(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetSelectorInfoByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExAcf_GetSelectorLabelInfo(void) { return 0; }
__attribute__((visibility("default"))) void criAtomExAcf_SetGlobalLabelToSelectorByIndex(void) {}
__attribute__((visibility("default"))) void criAtomExAcf_SetGlobalLabelToSelectorByName(void) {}
__attribute__((visibility("default"))) void criAtomExAsrRack_ApplyDspBusSnapshot(void) {}
__attribute__((visibility("default"))) void criAtomExAsrRack_AttachDspBusSetting(void) {}
__attribute__((visibility("default"))) void criAtomExAsrRack_Destroy(void) {}
__attribute__((visibility("default"))) void criAtomExAsrRack_DetachDspBusSetting(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_AttachBusAnalyzer(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_AttachBusAnalyzerByName(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_DetachBusAnalyzer(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_DetachBusAnalyzerByName(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_GetBusAnalyzerInfo(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_GetBusAnalyzerInfoByName(void) {}
__attribute__((visibility("default"))) float criAtomExAsr_GetEffectParameter(void) { return 0.0f; }
__attribute__((visibility("default"))) int32_t criAtomExAsr_RegisterEffectInterface(void) { return 0; }
__attribute__((visibility("default"))) void criAtomExAsr_SetBusMatrix(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_SetBusMatrixByName(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_SetBusSendLevel(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_SetBusSendLevelByName(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_SetBusVolume(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_SetBusVolumeByName(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_SetEffectBypass(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_SetEffectParameter(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_UnregisterEffectInterface(void) {}
__attribute__((visibility("default"))) void criAtomExAsr_UpdateEffectParameters(void) {}
__attribute__((visibility("default"))) int32_t criAtomExCategory_GetAttachedAisacInfoById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_GetAttachedAisacInfoByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_GetReactParameter(void) { return 0; }
__attribute__((visibility("default"))) float criAtomExCategory_GetVolumeById(void) { return 0.0f; }
__attribute__((visibility("default"))) float criAtomExCategory_GetVolumeByName(void) { return 0.0f; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_IsMutedById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_IsMutedByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_IsPausedById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_IsPausedByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_IsSoloedById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExCategory_IsSoloedByName(void) { return 0; }
__attribute__((visibility("default"))) void criAtomExCategory_MuteById(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_MuteByName(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_PauseById(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_PauseByName(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_SetAisacControlById(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_SetAisacControlByName(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_SetReactParameter(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_SetVolumeById(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_SetVolumeByName(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_SoloById(void) {}
__attribute__((visibility("default"))) void criAtomExCategory_SoloByName(void) {}
__attribute__((visibility("default"))) void criAtomExDebug_GetResourcesInfo(void) {}
__attribute__((visibility("default"))) void criAtomExOutputAnalyzer_AttachDspBusByName(void) {}
__attribute__((visibility("default"))) void criAtomExOutputAnalyzer_AttachExPlayer(void) {}
__attribute__((visibility("default"))) void* criAtomExOutputAnalyzer_Create(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomExOutputAnalyzer_Destroy(void) {}
__attribute__((visibility("default"))) void criAtomExOutputAnalyzer_DetachDspBusByName(void) {}
__attribute__((visibility("default"))) void criAtomExOutputAnalyzer_DetachExPlayer(void) {}
__attribute__((visibility("default"))) void criAtomExOutputAnalyzer_ExecuteQueuedPcmCapturerCallbacks(void) {}
__attribute__((visibility("default"))) void* criAtomExOutputAnalyzer_GetPcmData(void) { return (void*)0; }
__attribute__((visibility("default"))) float criAtomExOutputAnalyzer_GetRms(void) { return 0.0f; }
__attribute__((visibility("default"))) void* criAtomExOutputAnalyzer_GetSpectrumLevels(void) { return (void*)0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetAisacControlById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetAisacControlByName(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetBeatSyncInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetCurrentBlockIndex(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetFormatInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetNumPlayedSamples(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetParameterFloat32(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetParameterSint32(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetParameterUint32(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_GetPlaybackTrackInfo(void) { return 0; }
__attribute__((visibility("default"))) int64_t criAtomExPlayback_GetSequencePosition(void) { return 0; }

__attribute__((visibility("default")))
int32_t criAtomExPlayback_GetStatus(uint32_t id) { return get_playback_status(id); }

__attribute__((visibility("default")))
int64_t criAtomExPlayback_GetTime(uint32_t id) { return get_playback_time(id); }

__attribute__((visibility("default")))
int64_t criAtomExPlayback_GetTimeSyncedWithAudio(uint32_t id) { return get_playback_time(id); }
__attribute__((visibility("default"))) int32_t criAtomExPlayback_IsPaused(void) { return 0; }
__attribute__((visibility("default"))) void criAtomExPlayback_Pause(void) {}
__attribute__((visibility("default"))) void criAtomExPlayback_Resume(void) {}
__attribute__((visibility("default"))) void criAtomExPlayback_SetNextBlockIndex(void) {}

__attribute__((visibility("default")))
void criAtomExPlayback_Stop(uint32_t id) { stop_playback(id); }

__attribute__((visibility("default")))
void criAtomExPlayback_StopWithoutReleaseTime(uint32_t id) { stop_playback(id); }
__attribute__((visibility("default"))) void criAtomExPlayerParameter_RemoveParameter(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_AttachAisac(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_AttachFader(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_ClearSelectorLabels(void) {}

__attribute__((visibility("default")))
void* criAtomExPlayer_Create(const void* config, void* work, int32_t work_size) {
    (void)config; (void)work; (void)work_size;
    return alloc_player();
}

__attribute__((visibility("default")))
void criAtomExPlayer_Destroy(void* player) { free_player(player); }
__attribute__((visibility("default"))) void criAtomExPlayer_DetachAisac(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_DetachFader(void) {}
__attribute__((visibility("default"))) int32_t criAtomExPlayer_GetAttachedAisacInfo(void) { return 0; }
__attribute__((visibility("default"))) float criAtomExPlayer_GetParameterFloat32(void) { return 0.0f; }
__attribute__((visibility("default"))) int32_t criAtomExPlayer_GetParameterSint32(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayer_GetParameterUint32(void) { return 0; }
__attribute__((visibility("default"))) void* criAtomExPlayer_GetPlayerParameter(void) { return (void*)0; }

__attribute__((visibility("default")))
int32_t criAtomExPlayer_GetStatus(void* player) {
    FakePlayer* p = (FakePlayer*)player;
    return p ? p->status : 0;
}

__attribute__((visibility("default")))
int64_t criAtomExPlayer_GetTime(void* player) {
    FakePlayer* p = (FakePlayer*)player;
    if (!p || p->status == 0) return 0;
    return (now_ms() - p->begin_clock_ms) + p->start_time_ms;
}
__attribute__((visibility("default"))) int32_t criAtomExPlayer_IsFading(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomExPlayer_IsPaused(void) { return 0; }
__attribute__((visibility("default"))) void criAtomExPlayer_LimitLoopCount(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_Pause(void) {}

__attribute__((visibility("default")))
uint32_t criAtomExPlayer_Prepare(void* player) { return start_player((FakePlayer*)player, 1); }
__attribute__((visibility("default"))) void criAtomExPlayer_ResetFaderParameters(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_ResetParameters(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_Resume(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_Set3dListenerHn(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_Set3dSourceHn(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetAisacControlById(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetAisacControlByName(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetAsrRackId(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetBandpassFilterParameters(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetBiquadFilterParameters(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetBusSendLevel(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetBusSendLevelByName(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetBusSendLevelOffset(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetBusSendLevelOffsetByName(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetCategoryById(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetCategoryByName(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetContentId(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetCueId(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetCueIndex(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetCueName(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetCuePriority(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetData(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetDspParameter(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetEnvelopeAttackTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetEnvelopeDecayTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetEnvelopeHoldTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetEnvelopeReleaseTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetEnvelopeSustainLevel(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetFadeInStartOffset(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetFadeInTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetFadeOutEndDelay(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetFadeOutTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetFile(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetFirstBlockIndex(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetFormat(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetGroupNumber(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetNumChannels(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetPan3dAngle(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetPan3dInteriorDistance(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetPan3dVolume(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetPanType(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetPitch(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetPreDelayTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetRandomSeed(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetSamplingRate(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetSelectorLabel(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetSendLevel(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetSequencePrepareTime(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetSoundRendererType(void) {}

__attribute__((visibility("default")))
void criAtomExPlayer_SetStartTime(void* player, int64_t start_time_ms) {
    FakePlayer* p = (FakePlayer*)player;
    if (p) p->start_time_ms = start_time_ms;
}
__attribute__((visibility("default"))) void criAtomExPlayer_SetVoiceControlMethod(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetVoicePoolIdentifier(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetVoicePriority(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_SetVolume(void) {}

__attribute__((visibility("default")))
uint32_t criAtomExPlayer_Start(void* player) { return start_player((FakePlayer*)player, 2); }

__attribute__((visibility("default")))
void criAtomExPlayer_Stop(void* player) { stop_player((FakePlayer*)player); }

__attribute__((visibility("default")))
void criAtomExPlayer_StopWithoutReleaseTime(void* player) { stop_player((FakePlayer*)player); }
__attribute__((visibility("default"))) void criAtomExPlayer_UnsetCategory(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_Update(void) {}
__attribute__((visibility("default"))) void criAtomExPlayer_UpdateAll(void) {}
__attribute__((visibility("default"))) void criAtomExSoundObject_AddPlayer(void) {}
__attribute__((visibility("default"))) void* criAtomExSoundObject_Create(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomExSoundObject_DeleteAllPlayers(void) {}
__attribute__((visibility("default"))) void criAtomExSoundObject_DeletePlayer(void) {}
__attribute__((visibility("default"))) void criAtomExSoundObject_Destroy(void) {}
__attribute__((visibility("default"))) void* criAtomExVoicePool_AllocateRawPcmVoicePool(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void* criAtomExVoicePool_AllocateStandardVoicePool(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void* criAtomExVoicePool_AllocateWaveVoicePool(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomExVoicePool_AttachDspPitchShifter(void) {}
__attribute__((visibility("default"))) void criAtomExVoicePool_AttachDspTimeStretch(void) {}
__attribute__((visibility("default"))) void criAtomExVoicePool_DetachDsp(void) {}
__attribute__((visibility("default"))) void criAtomExVoicePool_Free(void) {}
__attribute__((visibility("default"))) void criAtomExVoicePool_GetNumUsedVoices(void) {}
__attribute__((visibility("default"))) void criAtomEx_ApplyDspBusSnapshot(void) {}
__attribute__((visibility("default"))) void criAtomEx_AttachDspBusSetting(void) {}
__attribute__((visibility("default"))) void criAtomEx_DetachDspBusSetting(void) {}
__attribute__((visibility("default"))) float criAtomEx_GetGameVariableById(void) { return 0.0f; }
__attribute__((visibility("default"))) float criAtomEx_GetGameVariableByName(void) { return 0.0f; }
__attribute__((visibility("default"))) int32_t criAtomEx_GetGameVariableInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomEx_GetNumGameVariables(void) { return 0; }
__attribute__((visibility("default"))) void criAtomEx_RegisterAcfData(void) {}

__attribute__((visibility("default")))
int32_t criAtomEx_RegisterAcfFile(void* binder, const char* path, void* work, int32_t workSize) {
    (void)binder; (void)path; (void)work; (void)workSize;
    return 1;
}
__attribute__((visibility("default"))) void criAtomEx_SetGameVariableById(void) {}
__attribute__((visibility("default"))) void criAtomEx_SetGameVariableByName(void) {}
__attribute__((visibility("default"))) void criAtomEx_SetRandomSeed(void) {}
__attribute__((visibility("default"))) void criAtomEx_UnregisterAcf(void) {}
__attribute__((visibility("default"))) void criAtomMicUnity_Finalize(void) {}
__attribute__((visibility("default"))) void criAtomMicUnity_Initialize(void) {}
__attribute__((visibility("default"))) void* criAtomMic_AttachEffect(void) { return (void*)0; }
__attribute__((visibility("default"))) int32_t criAtomMic_CalculateWorkSizeForEffect(void) { return 0; }
__attribute__((visibility("default"))) void* criAtomMic_Create(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void criAtomMic_Destroy(void) {}
__attribute__((visibility("default"))) void criAtomMic_DetachEffect(void) {}
__attribute__((visibility("default"))) int32_t criAtomMic_GetDefaultDevice(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomMic_GetDevice(void) { return 0; }
__attribute__((visibility("default"))) void* criAtomMic_GetEffectInstance(void) { return (void*)0; }
__attribute__((visibility("default"))) float criAtomMic_GetEffectParameter(void) { return 0.0f; }
__attribute__((visibility("default"))) int32_t criAtomMic_GetNumBufferredSamples(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomMic_GetNumChannels(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomMic_GetNumDevices(void) { return 0; }
__attribute__((visibility("default"))) void* criAtomMic_GetOutputReadStream(void) { return (void*)0; }
__attribute__((visibility("default"))) int32_t criAtomMic_GetSamplingRate(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomMic_IsFormatSupported(void) { return 0; }
__attribute__((visibility("default"))) int32_t criAtomMic_ReadData(void) { return 0; }
__attribute__((visibility("default"))) void criAtomMic_SetEffectBypass(void) {}
__attribute__((visibility("default"))) void criAtomMic_SetEffectParameter(void) {}
__attribute__((visibility("default"))) void criAtomMic_SetOutputWriteStream(void) {}
__attribute__((visibility("default"))) void criAtomMic_Start(void) {}
__attribute__((visibility("default"))) void criAtomMic_Stop(void) {}
__attribute__((visibility("default"))) void criAtomMic_UpdateEffectParameters(void) {}
__attribute__((visibility("default"))) void criAtom_GetPerformanceInfo(void) {}
__attribute__((visibility("default"))) void criAtom_ResetPerformanceMonitor(void) {}
__attribute__((visibility("default"))) void criAtom_SetAudioClientFormat_WASAPI(void) {}
__attribute__((visibility("default"))) void criAtom_SetAudioClientShareMode_WASAPI(void) {}
__attribute__((visibility("default"))) int32_t criFsBinder_BindCpk(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_BindDirectory(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_BindFile(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_BindFileSection(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_Create(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_Destroy(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_GetContentsFileInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_GetContentsFileInfoById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_GetContentsFileInfoByIndex(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_GetFileSize(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_GetFileSizeById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_GetStatus(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_SetPriority(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsBinder_Unbind(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsInstaller_Copy(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsInstaller_Create(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsInstaller_Destroy(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsInstaller_ExecuteMain(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsInstaller_GetProgress(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsInstaller_GetStatus(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsInstaller_Stop(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_Create(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_DecompressData(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_Destroy(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_GetRetryCount(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_GetStatus(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_Load(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_LoadById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_LoadWithoutDecompression(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_LoadWithoutDecompressionById(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_SetReadUnitSize(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsLoader_Stop(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_Copy(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_Create(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_Destroy(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_ExecuteMain(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_Finalize(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_GetCRC32(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_GetStatusInfo(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_Initialize(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_SetRequestHeader(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFsWebInstaller_Stop(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFs_GetNumBinds(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFs_GetNumUsedInstallers(void) { return 0; }
__attribute__((visibility("default"))) int32_t criFs_GetNumUsedLoaders(void) { return 0; }
__attribute__((visibility("default"))) int32_t criMana_IsStreamerManagerUsed(void) { return 0; }
__attribute__((visibility("default"))) void criMana_UseStreamerManager(void) {}
__attribute__((visibility("default"))) void criMvPly_AttachCodecInterface(void) {}
__attribute__((visibility("default"))) void* criWareUnity_GetAllocateFunc(void) { return (void*)0x1; }
__attribute__((visibility("default"))) void* criWareUnity_GetDeallocateFunc(void) { return (void*)0; }
__attribute__((visibility("default"))) void* criWareUnity_GetRenderEventFunc(void) { return (void*)0; }
__attribute__((visibility("default"))) void criWareUnity_SetErrorCallback(void) {}
__attribute__((visibility("default"))) void criWareUnity_SetRenderingEventOffsetForMana(void) {}
