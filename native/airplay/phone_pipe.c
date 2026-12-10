/* SPDX-License-Identifier: GPL-3.0-or-later
 * iPhone Control: bounded in-memory image bridge for the separate GPL receiver.
 * All normal UxPlay output is redirected to stderr. Only IPM1 goes to stdout.
 */
#include "phone_pipe.h"
#include <gst/app/gstappsink.h>
#include <stdio.h>
#include <string.h>
#include <stdint.h>
#include <stdlib.h>
#ifdef _WIN32
#include <io.h>
#include <fcntl.h>
#define PIPE_WRITE _write
#define PIPE_READ _read
#define PIPE_DUP _dup
#define PIPE_DUP2 _dup2
#else
#include <unistd.h>
#define PIPE_WRITE write
#define PIPE_READ read
#define PIPE_DUP dup
#define PIPE_DUP2 dup2
#endif

#define MAX_IMAGE (8u * 1024u * 1024u)
static gboolean enabled = FALSE;
static gint stopping = 0;
static gint connected = 0;
static gint has_frame = 0;
static int output_fd = -1;
static GMutex queue_mutex;
static GCond queue_condition;
static GBytes *latest = NULL;
static gint64 latest_at = 0;
static guint64 generation = 0;
static guint64 latest_generation = 0;
static const char *next_status = NULL;
static FILE *diagnostic_file = NULL;
static GMutex diagnostic_mutex;
static guint diagnostic_counts[PHONE_DIAG_COUNT];
static guint diagnostic_records = 0;
static size_t diagnostic_bytes = 0;
static gint64 diagnostic_started_at = 0;

void phone_pipe_renderer_error(GstMessage *message, const GError *error, const char *debug) {
    if (!diagnostic_file || !error) return;
    const char *domain = "other", *stage = "other", *reason = "other";
    if (error->domain == GST_CORE_ERROR) domain = "core";
    else if (error->domain == GST_STREAM_ERROR) domain = "stream";
    else if (error->domain == GST_RESOURCE_ERROR) domain = "resource";
    else if (error->domain == GST_LIBRARY_ERROR) domain = "library";
    if (message && GST_IS_ELEMENT(GST_MESSAGE_SRC(message))) {
        GstElementFactory *factory = gst_element_get_factory(GST_ELEMENT(GST_MESSAGE_SRC(message)));
        const char *name = factory ? gst_plugin_feature_get_name(GST_PLUGIN_FEATURE(factory)) : NULL;
        static const char *allowed[] = {"appsrc", "queue", "h264parse", "h265parse", "avdec_h264", "avdec_h265",
            "videoconvert", "videoscale", "videorate", "jpegenc", "appsink", "capsfilter", "decodebin"};
        for (unsigned i = 0; name && i < G_N_ELEMENTS(allowed); ++i)
            if (!strcmp(name, allowed[i])) { stage = allowed[i]; break; }
    }
    /* Inspect known tokens in memory, but never serialize error/debug text. */
    const char *detail = debug ? debug : "";
    const char *text = error->message ? error->message : "";
    if (strstr(detail, "not-negotiated") || strstr(text, "not-negotiated")) reason = "not_negotiated";
    else if (strstr(detail, "not-linked") || strstr(text, "not-linked")) reason = "not_linked";
    else if (strstr(text, "No valid frames")) reason = "no_valid_frames";
    else if (strstr(text, "not supported") || strstr(detail, "not supported")) reason = "unsupported";
    else if (strstr(text, "Internal data stream error")) reason = "internal_stream";
    int code = error->code >= 0 && error->code <= 64 ? error->code : 0;
    g_mutex_lock(&diagnostic_mutex);
    if (diagnostic_records < 1000 && diagnostic_bytes < 65536) {
        char line[256];
        gint64 elapsed = (g_get_monotonic_time() - diagnostic_started_at) / 1000;
        int length = snprintf(line, sizeof(line), "{\"elapsed_ms\":%lld,\"event\":\"renderer_detail\",\"count\":%u,\"domain\":\"%s\",\"code\":%d,\"stage\":\"%s\",\"reason\":\"%s\"}\n",
            (long long)elapsed, ++diagnostic_counts[PHONE_DIAG_RENDERER_DETAIL], domain, code, stage, reason);
        if (length > 0 && (size_t)length < sizeof(line) && diagnostic_bytes + (size_t)length <= 65536) {
            fwrite(line, 1, (size_t)length, diagnostic_file); fflush(diagnostic_file);
            diagnostic_bytes += (size_t)length; diagnostic_records++;
        }
    }
    g_mutex_unlock(&diagnostic_mutex);
}

void phone_pipe_diagnostic(unsigned int event) {
    static const char *names[] = {
#define PHONE_DIAGNOSTIC_NAME(name, text) text,
        PHONE_DIAGNOSTIC_EVENTS(PHONE_DIAGNOSTIC_NAME)
        PHONE_MIRROR_DIAGNOSTIC_EVENTS(PHONE_DIAGNOSTIC_NAME)
#undef PHONE_DIAGNOSTIC_NAME
    };
    if (!diagnostic_file || event >= PHONE_DIAG_COUNT) return;
    g_mutex_lock(&diagnostic_mutex);
    if (diagnostic_records < 1000 && diagnostic_bytes < 65536) {
        char line[160];
        gint64 elapsed = (g_get_monotonic_time() - diagnostic_started_at) / 1000;
        int length = snprintf(line, sizeof(line), "{\"elapsed_ms\":%lld,\"event\":\"%s\",\"count\":%u}\n",
            (long long) elapsed, names[event], ++diagnostic_counts[event]);
        if (length > 0 && (size_t)length < sizeof(line) && diagnostic_bytes + (size_t)length <= 65536) {
            fwrite(line, 1, (size_t)length, diagnostic_file);
            fflush(diagnostic_file);
            diagnostic_bytes += (size_t)length;
            diagnostic_records++;
        }
    }
    g_mutex_unlock(&diagnostic_mutex);
}

static void diagnostic_init(void) {
    const char *path = getenv("IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS");
    if (!path || !*path) return;
#ifdef _WIN32
    /* Explicit local absolute path only: no UNC/share or relative destinations. */
    if (strlen(path) < 4 || !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
        path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return;
#else
    if (path[0] != '/') return;
#endif
    diagnostic_file = fopen(path, "wb");
    if (diagnostic_file) {
        diagnostic_started_at = g_get_monotonic_time();
        phone_pipe_diagnostic(PHONE_DIAG_INITIALIZED);
    }
}

static gboolean write_all(const void *data, size_t size) {
    const unsigned char *cursor = (const unsigned char *) data;
    while (size) {
        int sent = PIPE_WRITE(output_fd, cursor, (unsigned int) size);
        if (sent <= 0) { g_atomic_int_set(&stopping, 1); return FALSE; }
        cursor += sent;
        size -= sent;
    }
    return TRUE;
}

static gboolean packet(unsigned char type, const void *data, size_t size) {
    unsigned char header[5] = { type, (unsigned char) size, (unsigned char)(size >> 8),
        (unsigned char)(size >> 16), (unsigned char)(size >> 24) };
    return write_all(header, sizeof(header)) && write_all(data, size);
}

static gpointer writer_thread(gpointer unused) {
    (void) unused;
    for (;;) {
        GBytes *frame = NULL;
        const char *status = NULL;
        gint64 captured_at = 0;
        guint64 frame_generation = 0;
        g_mutex_lock(&queue_mutex);
        while (!next_status && !latest && !g_atomic_int_get(&stopping))
            g_cond_wait(&queue_condition, &queue_mutex);
        if (g_atomic_int_get(&stopping)) { g_mutex_unlock(&queue_mutex); break; }
        if (next_status) { status = next_status; next_status = NULL; }
        else { frame = latest; latest = NULL; captured_at = latest_at; frame_generation = latest_generation; }
        g_mutex_unlock(&queue_mutex);
        if (status) {
            char json[100];
            int size = snprintf(json, sizeof(json), "{\"code\":\"%s\"}", status);
            if (size <= 0 || (size_t)size >= sizeof(json) || !packet(1, json, (size_t)size)) break;
        } else if (frame) {
            gsize size;
            const void *data = g_bytes_get_data(frame, &size);
            gboolean success = TRUE;
            g_mutex_lock(&queue_mutex);
            gboolean current = frame_generation == generation && g_atomic_int_get(&connected);
            g_mutex_unlock(&queue_mutex);
            /* Drop a queued old image instead of presenting it as a new sample. */
            if (current && g_get_monotonic_time() - captured_at < 1000000)
                success = packet(3, data, size);
            g_bytes_unref(frame);
            if (!success) break;
        }
    }
    return NULL;
}

static gpointer input_thread(gpointer unused) {
    (void) unused;
    char line[16];
    size_t used = 0;
    char next;
    for (;;) {
        int count = PIPE_READ(0, &next, 1);
        if (count <= 0) break;
        if (next == '\n') {
            line[used] = 0;
            if (!strcmp(line, "stop") || !strcmp(line, "stop\r")) break;
            used = 0;
        } else if (used + 1 < sizeof(line)) line[used++] = next;
        else break;
    }
    g_atomic_int_set(&stopping, 1);
    g_cond_signal(&queue_condition);
    return NULL;
}

void phone_pipe_init(void) {
    const char *value = getenv("IPHONE_CONTROL_PIPE");
    if (!value || strcmp(value, "1")) return;
    output_fd = PIPE_DUP(1);
    if (output_fd < 0 || PIPE_DUP2(2, 1) < 0) exit(1);
#ifdef _WIN32
    _setmode(output_fd, _O_BINARY);
    _setmode(0, _O_BINARY);
#endif
    enabled = TRUE;
    diagnostic_init();
    if (!write_all("IPM1", 4)) exit(1);
    g_thread_unref(g_thread_new("phone-pipe-writer", writer_thread, NULL));
    g_thread_unref(g_thread_new("phone-pipe-input", input_thread, NULL));
}

gboolean phone_pipe_enabled(void) { return enabled; }
gboolean phone_pipe_stop_requested(void) { return enabled && g_atomic_int_get(&stopping); }
gboolean phone_pipe_has_frame(void) { return enabled && g_atomic_int_get(&has_frame); }
void phone_pipe_fail(void) {
    if (!enabled) return;
    g_atomic_int_set(&connected, 0);
    g_atomic_int_set(&stopping, 1);
    g_cond_signal(&queue_condition);
}

void phone_pipe_status(const char *code) {
    if (!enabled) return;
    /* Only literal, identity-free values enter the IPC status stream. */
    const char *status = NULL;
    if (!strcmp(code, "waiting_for_sender")) status = "waiting_for_sender";
    else if (!strcmp(code, "connected")) status = "connected";
    else if (!strcmp(code, "sender_disconnected")) status = "sender_disconnected";
    else if (!strcmp(code, "streaming")) status = "streaming";
    if (!status) return;
    g_mutex_lock(&queue_mutex);
    next_status = status;
    g_cond_signal(&queue_condition);
    g_mutex_unlock(&queue_mutex);
}

void phone_pipe_connected(void) {
    if (!enabled) return;
    g_mutex_lock(&queue_mutex);
    generation++;
    if (latest) { g_bytes_unref(latest); latest = NULL; }
    g_atomic_int_set(&connected, 1);
    g_atomic_int_set(&has_frame, 0);
    next_status = "connected";
    g_cond_signal(&queue_condition);
    g_mutex_unlock(&queue_mutex);
}

void phone_pipe_disconnected(void) {
    if (!enabled) return;
    g_atomic_int_set(&connected, 0);
    g_atomic_int_set(&has_frame, 0);
    g_mutex_lock(&queue_mutex);
    generation++;
    if (latest) { g_bytes_unref(latest); latest = NULL; }
    next_status = "sender_disconnected";
    g_cond_signal(&queue_condition);
    g_mutex_unlock(&queue_mutex);
}

static GstFlowReturn new_sample(GstAppSink *sink, gpointer unused) {
    (void) unused;
    /* Snapshot before pulling: a transition during pull/copy invalidates it. */
    g_mutex_lock(&queue_mutex);
    guint64 sample_generation = generation;
    g_mutex_unlock(&queue_mutex);
    GstSample *sample = gst_app_sink_pull_sample(sink);
    if (!sample) return GST_FLOW_EOS;
    GstCaps *caps = gst_sample_get_caps(sample);
    GstStructure *description = caps ? gst_caps_get_structure(caps, 0) : NULL;
    int width = 0, height = 0;
    GstBuffer *buffer = gst_sample_get_buffer(sample);
    GstMapInfo map;
    if (g_atomic_int_get(&connected) && description &&
        gst_structure_get_int(description, "width", &width) &&
        gst_structure_get_int(description, "height", &height) &&
        width > 0 && height > 0 && width <= 1600 && height <= 1600 &&
        buffer && gst_buffer_get_size(buffer) <= MAX_IMAGE && gst_buffer_map(buffer, &map, GST_MAP_READ)) {
        if (map.size >= 4 && map.data[0] == 0xff && map.data[1] == 0xd8 &&
            map.data[map.size - 2] == 0xff && map.data[map.size - 1] == 0xd9) {
            GBytes *copy = g_bytes_new(map.data, map.size);
            g_mutex_lock(&queue_mutex);
            if (sample_generation == generation && g_atomic_int_get(&connected)) {
                if (!g_atomic_int_get(&has_frame)) phone_pipe_diagnostic(PHONE_DIAG_FIRST_FRAME);
                g_atomic_int_set(&has_frame, 1);
                if (latest) g_bytes_unref(latest);
                latest = copy;
                latest_at = g_get_monotonic_time();
                latest_generation = sample_generation;
                g_cond_signal(&queue_condition);
            } else g_bytes_unref(copy);
            g_mutex_unlock(&queue_mutex);
        }
        gst_buffer_unmap(buffer, &map);
    }
    gst_sample_unref(sample);
    return phone_pipe_stop_requested() ? GST_FLOW_EOS : GST_FLOW_OK;
}

void phone_pipe_attach(GstElement *pipeline) {
    if (!enabled) return;
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline), "iphone_frames");
    if (!sink) { g_atomic_int_set(&stopping, 1); return; }
    g_signal_connect(sink, "new-sample", G_CALLBACK(new_sample), NULL);
    gst_object_unref(sink);
}
