/* Synthetic producer: no sockets, pairing, phone or filesystem image writes. */
#include "phone_pipe.h"
#include <gst/gst.h>
#include <stdio.h>
#include <string.h>
int main(int argc, char **argv) {
    phone_pipe_init();
    if (argc == 2 && !strcmp(argv[1], "renderer-diagnostics")) {
        gst_init(&argc, &argv);
        GstElement *source = gst_element_factory_make("appsrc", "PRIVATE-SOURCE-NAME");
        if (!source) return 3;
        GError *error = g_error_new_literal(GST_STREAM_ERROR, GST_STREAM_ERROR_FAILED, "PRIVATE-ERROR-TEXT");
        GstMessage *message = gst_message_new_error(GST_OBJECT(source), error, "PRIVATE-DEBUG-TEXT not-negotiated");
        phone_pipe_renderer_error(message, error, "PRIVATE-DEBUG-TEXT not-negotiated");
        g_error_free(error); gst_message_unref(message); gst_object_unref(source);
        return 0;
    }
    if (argc == 2 && !strcmp(argv[1], "diagnostics")) {
        for (int i = 0; i < 3000; ++i) phone_pipe_diagnostic(PHONE_DIAG_TCP_OPENED);
        phone_pipe_diagnostic(999999); /* Unsupported values cannot become text. */
        return 0;
    }
    gst_init(&argc, &argv);
    phone_pipe_connected();
    GError *error = NULL;
    GstElement *pipeline = gst_parse_launch("videotestsrc is-live=true num-buffers=90 ! video/x-raw,width=320,height=640,framerate=30/1 ! videoconvert ! jpegenc quality=85 ! appsink name=iphone_frames emit-signals=true max-buffers=1 drop=true sync=false", &error);
    if (error || !pipeline) { fprintf(stderr,"pipeline failure\n"); return 2; }
    phone_pipe_attach(pipeline);
    GstBus *bus = gst_element_get_bus(pipeline);
    gst_element_set_state(pipeline, GST_STATE_PLAYING);
    int result = 0;
    for (int i = 0; i < 120 && !phone_pipe_stop_requested(); i++) {
        GstMessage *message = gst_bus_timed_pop_filtered(bus, 100 * GST_MSECOND, GST_MESSAGE_EOS | GST_MESSAGE_ERROR);
        if (message) { result = GST_MESSAGE_TYPE(message) == GST_MESSAGE_ERROR ? 3 : 0; gst_message_unref(message); break; }
    }
    gst_element_set_state(pipeline, GST_STATE_NULL);
    phone_pipe_disconnected();
    g_usleep(100000);
    gst_object_unref(bus); gst_object_unref(pipeline);
    return result;
}
