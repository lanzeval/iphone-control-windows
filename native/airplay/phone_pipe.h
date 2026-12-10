/* SPDX-License-Identifier: GPL-3.0-or-later */
#pragma once
#include <gst/gst.h>
#include "phone_diagnostics.h"
#ifdef __cplusplus
extern "C" {
#endif
void phone_pipe_init(void);
gboolean phone_pipe_enabled(void);
gboolean phone_pipe_stop_requested(void);
gboolean phone_pipe_has_frame(void);
void phone_pipe_fail(void);
void phone_pipe_diagnostic(unsigned int event);
void phone_pipe_renderer_error(GstMessage *message, const GError *error, const char *debug);
void phone_pipe_status(const char *code);
void phone_pipe_connected(void);
void phone_pipe_disconnected(void);
void phone_pipe_attach(GstElement *pipeline);
#ifdef __cplusplus
}
#endif
