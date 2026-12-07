/*
 * mbaudio: thin playback shim over miniaudio's ma_device for MusicBurner (spec §6.4).
 *
 * The managed side never maps miniaudio structures (they change between versions); it only
 * calls the five exported functions below. Output is fixed: 44 100 Hz, signed 16-bit,
 * 2 channels interleaved, default playback device, shared mode, conservative (100 ms)
 * periods: latency does not matter for a CD player, and a larger device buffer absorbs GC
 * and scheduler stalls of the managed fill callback.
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
/* event: 1 = device lost (stopped without mbp_stop/mbp_close, and not restarted by miniaudio). */
typedef void (*mbp_notify_fn)(void* user, int event);

#define MBP_EVENT_DEVICE_LOST 1

/*
 * miniaudio 0.11.26 (WASAPI) follows a default-device change by stopping the device
 * (ma_device_stop: a "stopped" notification), rerouting it ("rerouted") and starting it again
 * ("started"); see ma_IMMNotificationClient_OnDefaultDeviceChanged. An unrequested "stopped"
 * is therefore only a candidate loss: it is reported when neither "started" nor "rerouted"
 * follows within this time.
 */
#define MBP_LOST_GRACE_MS 2000
#define MBP_LOST_POLL_MS 50

typedef struct
{
    ma_context context;
    ma_device device;
    mbp_fill_fn fill;
    mbp_notify_fn notify;
    void* user;
    /* 1 while the application wants the device stopped; a "stopped" notification seen while
       it is 0 means the backend stopped on its own (device unplugged, disabled, rerouted...). */
    atomic_int stopRequested;
    /* 1 between an unrequested "stopped" and the "started"/"rerouted" that cancels it. */
    atomic_int lostPending;
    /* Watcher thread: reports a pending loss once MBP_LOST_GRACE_MS have passed. */
    atomic_int quit;
    ma_event wake;
    ma_thread watcher;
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
    switch (notification->type) {
    case ma_device_notification_type_stopped:
        if (atomic_load(&player->stopRequested) == 0) {
            atomic_store(&player->lostPending, 1);
            ma_event_signal(&player->wake);
        }
        break;
    case ma_device_notification_type_started:
    case ma_device_notification_type_rerouted:
        atomic_store(&player->lostPending, 0);
        break;
    default:
        break;
    }
}

static ma_thread_result MA_THREADCALL mbp_watcher(void* data)
{
    mbp_player* player = (mbp_player*)data;
    ma_uint32 waited;

    for (;;) {
        ma_event_wait(&player->wake);
        if (atomic_load(&player->quit)) {
            break;
        }
        for (waited = 0; waited < MBP_LOST_GRACE_MS && !atomic_load(&player->quit)
                         && atomic_load(&player->lostPending); waited += MBP_LOST_POLL_MS) {
            ma_sleep(MBP_LOST_POLL_MS);
        }
        if (atomic_load(&player->quit)) {
            break;
        }
        if (atomic_exchange(&player->lostPending, 0) != 0
            && atomic_load(&player->stopRequested) == 0
            && player->notify != NULL) {
            player->notify(player->user, MBP_EVENT_DEVICE_LOST);
        }
    }
    return (ma_thread_result)0;
}

/* Ends the watcher thread; no notify call is in progress or will follow. */
static void mbp_stop_watcher(mbp_player* player)
{
    atomic_store(&player->quit, 1);
    ma_event_signal(&player->wake);
    ma_thread_wait(&player->watcher);
    ma_event_uninit(&player->wake);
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
    atomic_init(&player->lostPending, 0);
    atomic_init(&player->quit, 0);

    result = ma_event_init(&player->wake);
    if (result != MA_SUCCESS) {
        free(player);
        return result;
    }
    result = ma_thread_create(&player->watcher, ma_thread_priority_default, 0, mbp_watcher, player, NULL);
    if (result != MA_SUCCESS) {
        ma_event_uninit(&player->wake);
        free(player);
        return result;
    }

    result = nullBackend
        ? ma_context_init(nullBackends, 1, NULL, &player->context)
        : ma_context_init(NULL, 0, NULL, &player->context);
    if (result != MA_SUCCESS) {
        mbp_stop_watcher(player);
        free(player);
        return result;
    }

    config = ma_device_config_init(ma_device_type_playback);
    config.playback.pDeviceID = NULL;           /* default device (followed when it changes) */
    config.playback.format = ma_format_s16;
    config.playback.channels = 2;
    config.playback.shareMode = ma_share_mode_shared;
    config.sampleRate = 44100;
    config.performanceProfile = ma_performance_profile_conservative; /* 100 ms periods */
    config.dataCallback = mbp_data_callback;
    config.notificationCallback = mbp_notification_callback;
    config.pUserData = player;

    result = ma_device_init(&player->context, &config, &player->device);
    if (result != MA_SUCCESS) {
        ma_context_uninit(&player->context);
        mbp_stop_watcher(player);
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
    atomic_store(&player->lostPending, 0);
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
    atomic_store(&player->lostPending, 0);
    return ma_device_stop(&player->device);
}

/* Returns when no fill or notify call is in progress or will follow. */
MBP_API void mbp_close(void* handle)
{
    mbp_player* player = (mbp_player*)handle;

    if (player == NULL) {
        return;
    }
    atomic_store(&player->stopRequested, 1);
    ma_device_uninit(&player->device);
    ma_context_uninit(&player->context);
    mbp_stop_watcher(player);
    free(player);
}

MBP_API const char* mbp_version(void)
{
    return MA_VERSION_STRING;
}
