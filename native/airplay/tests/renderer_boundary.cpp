/* SPDX-License-Identifier: GPL-3.0-or-later
 * Link actual receiver callbacks and renderer; never call its server main. */
#define main unused_upstream_main
#include UXPLAY_SOURCE_FILE
#undef main
#include <gst/app/gstappsink.h>

static void require(bool condition, const char *message) {
    if (!condition) { fprintf(stderr, "boundary assertion: %s\n", message); exit(3); }
}

static void feed_color(const char *color, bool hevc, int fps = 30) {
    std::string launch = "videotestsrc is-live=true num-buffers=36 pattern=";
    launch += color;
    launch += " ! video/x-raw,width=320,height=640,framerate=";
    launch += std::to_string(fps) + "/1 ! videoconvert ! ";
    launch += hevc ? "x265enc tune=zerolatency speed-preset=ultrafast log-level=none ! h265parse ! video/x-h265" : "openh264enc ! h264parse ! video/x-h264";
    launch += ",stream-format=byte-stream,alignment=au ! appsink name=encoded sync=false";
    GError *error = NULL;
    GstElement *encoder = gst_parse_launch(launch.c_str(), &error);
    require(encoder && !error, "synthetic video encoder unavailable");
    GstElement *sink = gst_bin_get_by_name(GST_BIN(encoder), "encoded");
    gst_element_set_state(encoder, GST_STATE_PLAYING);
    for (;;) {
        GstSample *sample = gst_app_sink_try_pull_sample(GST_APP_SINK(sink), 3 * GST_SECOND);
        if (!sample) break;
        GstMapInfo map;
        GstBuffer *buffer = gst_sample_get_buffer(sample);
        require(gst_buffer_map(buffer, &map, GST_MAP_READ), "encoded sample mapping");
        int length = (int) map.size, nal_count = 1;
        uint64_t time = 0;
        video_renderer_render_buffer(map.data, &length, &nal_count, &time);
        gst_buffer_unmap(buffer, &map);
        gst_sample_unref(sample);
    }
    gst_element_set_state(encoder, GST_STATE_NULL);
    gst_object_unref(sink); gst_object_unref(encoder);
}

int main(int argc, char **argv) {
    phone_pipe_init();
    gst_init(&argc, &argv);
    logger_t *test_logger = logger_init();
    logger_set_level(test_logger, LOGGER_ERR);
    videoflip_t flip[2] = { NONE, NONE };
    const char *test_decoder = argc > 1 && !strcmp(argv[1], "default") ? "decodebin" : "avdec_h264";
    int hevc_fps = argc > 2 ? atoi(argv[2]) : 30;
    require(hevc_fps > 0 && hevc_fps <= 60, "synthetic frame rate range");
    video_renderer_init(test_logger, "Synthetic", flip, "h264parse", "", test_decoder,
        "videoconvert ! identity sleep-time=80000", "fakesink", "", false, false, true, false, 3, NULL);
    video_geometry_t geometry = {320, 640, 0, 0, 320, 640};
    conn_init(NULL); /* A control/probe connection remains open throughout. */
    missed_feedback_limit = 6;
    missed_feedback = 60;
    feedback_callback(NULL);
    require(missed_feedback == 61 && !phone_pipe_stop_requested(), "PIN grace must survive more than six seconds");
    mirror_video_running(NULL, true);
    require(!phone_pipe_has_frame(), "fresh stream must start without a frame");
    require(video_renderer_choose_codec_and_size(false, false, &geometry) == 0, "first codec selection");
    feed_color("red", false);
    require(phone_pipe_has_frame(), "red stream must decode a real frame");
    feedback_callback(NULL);
    require(missed_feedback == 1, "first-frame liveness countdown must reset");
    /* Stop producer with old decoder work still queued. This uses the actual
     * production negotiated-stream callback, including its synchronous drain. */
    mirror_video_running(NULL, false);
    require(!phone_pipe_has_frame(), "disconnect must invalidate the image");
    mirror_video_running(NULL, true);
    require(!phone_pipe_has_frame(), "new sender must not inherit old image state");
    require(open_connections == 1, "sender boundary must not need TCP count zero");
    require(video_renderer_choose_codec_and_size(false, true, &geometry) == 0, "HEVC codec selection");
    feed_color("blue", true, hevc_fps);
    g_usleep(400000);
    require(phone_pipe_has_frame(), "blue stream must decode a real frame");
    mirror_video_running(NULL, false);
    mirror_video_running(NULL, true);
    require(!phone_pipe_has_frame(), "third sender must not inherit HEVC image state");
    require(video_renderer_choose_codec_and_size(false, false, &geometry) == 0, "H264 must remain available after HEVC");
    feed_color("green", false);
    g_usleep(400000);
    require(phone_pipe_has_frame(), "green stream must decode a real frame");
    mirror_video_running(NULL, true); /* Deliberate overlapping sender. */
    require(phone_pipe_stop_requested(), "overlap must fail closed");
    video_renderer_destroy();
    logger_destroy(test_logger);
    return 0;
}
