/*
 * mbaudio: thin playback shim over miniaudio's ma_device for MusicBurner (spec §6.4).
 *
 * The managed side never maps miniaudio structures (they change between versions); it only
 * calls the six exported functions below. Output is fixed: 44 100 Hz, signed 16-bit,
 * 2 channels interleaved, default playback device, shared mode.
 *
 * Built by build-win-x64.sh. Only the functions marked MBP_API are exported: as soon as one
 * symbol carries dllexport, the MinGW linker stops exporting every global symbol.
 */
#define MINIAUDIO_IMPLEMENTATION
#include "miniaudio.h"

#include <stdatomic.h>
#include <stdint.h>
#include <stdlib.h>

#if defined(_WIN32)
#define MBP_API __declspec(dllexport)
#else
#define MBP_API __attribute__((visibility("default")))
#endif

/* Fills frameCount frames (frameCount * 2 int16 samples). Runs on the real-time audio thread. */
typedef void (*mbp_fill_fn)(void* user, int16_t* frames, uint32_t frameCount);
/* event: 1 = device lost (stopped without mbp_stop/mbp_close). */
typedef void (*mbp_notify_fn)(void* user, int event);

#define MBP_EVENT_DEVICE_LOST 1

typedef struct
{
    ma_context context;
    ma_device device;
    mbp_fill_fn fill;
    mbp_notify_fn notify;
    void* user;
    /* 1 while the application wants the device stopped; a "stopped" notification seen while
       it is 0 means the backend stopped on its own (device unplugged, disabled, ...). */
    atomic_int stopRequested;
} mbp_player;

static void mbp_data_callback(ma_device* device, void* output, const void* input, ma_uint32 frameCount)
{
    mbp_player* player = (mbp_player*)device->pUserData;
    (void)input;
    player->fill(player->user, (int16_t*)output, frameCount);
}

static void mbp_notification_callback(const ma_device_notification* notification)
{
    mbp_player* player = (mbp_player*)notification->pDevice->pUserData;
    if (notification->type == ma_device_notification_type_stopped
        && atomic_load(&player->stopRequested) == 0
        && player->notify != NULL) {
        player->notify(player->user, MBP_EVENT_DEVICE_LOST);
    }
}

MBP_API int mbp_open(int nullBackend, mbp_fill_fn fill, mbp_notify_fn notify, void* user, void** handle)
{
    ma_backend nullBackends[] = { ma_backend_null };
    ma_device_config config;
    ma_result result;
    mbp_player* player;

    if (fill == NULL || handle == NULL) {
        return MA_INVALID_ARGS;
    }
    *handle = NULL;

    player = (mbp_player*)calloc(1, sizeof(*player));
    if (player == NULL) {
        return MA_OUT_OF_MEMORY;
    }
    player->fill = fill;
    player->notify = notify;
    player->user = user;
    atomic_init(&player->stopRequested, 1);

    result = nullBackend
        ? ma_context_init(nullBackends, 1, NULL, &player->context)
        : ma_context_init(NULL, 0, NULL, &player->context);
    if (result != MA_SUCCESS) {
        free(player);
        return result;
    }

    config = ma_device_config_init(ma_device_type_playback);
    config.playback.pDeviceID = NULL;           /* default device (followed when it changes) */
    config.playback.format = ma_format_s16;
    config.playback.channels = 2;
    config.playback.shareMode = ma_share_mode_shared;
    config.sampleRate = 44100;
    config.dataCallback = mbp_data_callback;
    config.notificationCallback = mbp_notification_callback;
    config.pUserData = player;

    result = ma_device_init(&player->context, &config, &player->device);
    if (result != MA_SUCCESS) {
        ma_context_uninit(&player->context);
        free(player);
        return result;
    }

    *handle = player;
    return MA_SUCCESS;
}

MBP_API int mbp_start(void* handle)
{
    mbp_player* player = (mbp_player*)handle;
    ma_result result;

    if (player == NULL) {
        return MA_INVALID_ARGS;
    }
    atomic_store(&player->stopRequested, 0);
    result = ma_device_start(&player->device);
    if (result != MA_SUCCESS) {
        atomic_store(&player->stopRequested, 1);
    }
    return result;
}

/* Returns when the device is stopped: no fill callback is in progress or will follow. */
MBP_API int mbp_stop(void* handle)
{
    mbp_player* player = (mbp_player*)handle;

    if (player == NULL) {
        return MA_INVALID_ARGS;
    }
    atomic_store(&player->stopRequested, 1);
    return ma_device_stop(&player->device);
}

MBP_API void mbp_close(void* handle)
{
    mbp_player* player = (mbp_player*)handle;

    if (player == NULL) {
        return;
    }
    atomic_store(&player->stopRequested, 1);
    ma_device_uninit(&player->device);
    ma_context_uninit(&player->context);
    free(player);
}

MBP_API const char* mbp_version(void)
{
    return MA_VERSION_STRING;
}
