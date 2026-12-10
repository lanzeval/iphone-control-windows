/* SPDX-License-Identifier: GPL-3.0-or-later
 * Fixed event vocabulary only. Never pass remote text or identifiers. */
#pragma once
#define PHONE_DIAGNOSTIC_EVENTS(X) \
 X(INITIALIZED, "initialized") \
 X(TCP_OPENED, "tcp_opened") \
 X(TCP_CLOSED, "tcp_closed") \
 X(REQUEST_INFO, "request_info") \
 X(REQUEST_OPTIONS, "request_options") \
 X(REQUEST_PAIR_PIN_START, "request_pair_pin_start") \
 X(REQUEST_PAIR_SETUP_PIN, "request_pair_setup_pin") \
 X(REQUEST_PAIR_SETUP, "request_pair_setup") \
 X(REQUEST_PAIR_VERIFY, "request_pair_verify") \
 X(REQUEST_FP_SETUP, "request_fp_setup") \
 X(REQUEST_SETUP, "request_setup") \
 X(REQUEST_RECORD, "request_record") \
 X(REQUEST_FEEDBACK, "request_feedback") \
 X(REQUEST_TEARDOWN, "request_teardown") \
 X(REQUEST_OTHER, "request_other") \
 X(REJECTED_HEADERS, "rejected_headers") \
 X(REJECTED_CSEQ, "rejected_cseq") \
 X(IGNORED_NO_CSEQ, "ignored_no_cseq") \
 X(REJECTED_CONFLICT, "rejected_conflict") \
 X(AUTH_CHALLENGE, "auth_challenge") \
 X(AUTH_SUCCEEDED, "auth_succeeded") \
 X(AUTH_FAILED, "auth_failed") \
 X(PAIRING_FAILED, "pairing_failed") \
 X(PAIR_SETUP_INVALID, "pair_setup_invalid") \
 X(PAIR_VERIFY_INVALID, "pair_verify_invalid") \
 X(PAIR_VERIFY_FAILED, "pair_verify_failed") \
 X(FP_SETUP_INVALID, "fp_setup_invalid") \
 X(FP_SETUP_UNSUPPORTED, "fp_setup_unsupported") \
 X(RESPONSE_OK, "response_ok") \
 X(RESPONSE_UNAUTHORIZED, "response_unauthorized") \
 X(RESPONSE_REJECTED, "response_rejected") \
 X(RESPONSE_OTHER, "response_other") \
 X(MIRROR_STARTED, "mirror_started") \
 X(MIRROR_STOPPED, "mirror_stopped") \
 X(FIRST_FRAME, "first_frame") \
 X(OVERLAP_REJECTED, "overlap_rejected") \
 X(FEEDBACK_TIMEOUT, "feedback_timeout")
/* Mirror transport/codec reasons contain no sender data or packet bytes. */
#define PHONE_MIRROR_DIAGNOSTIC_EVENTS(X) \
 X(MIRROR_ACCEPTED, "mirror_accepted") \
 X(MIRROR_SELECT_FAILED, "mirror_select_failed") \
 X(MIRROR_ACCEPT_FAILED, "mirror_accept_failed") \
 X(MIRROR_TIMEOUT_CONFIG_FAILED, "mirror_timeout_config_failed") \
 X(MIRROR_HEADER_CLOSED, "mirror_header_closed") \
 X(MIRROR_HEADER_READ_FAILED, "mirror_header_read_failed") \
 X(MIRROR_PAYLOAD_CLOSED, "mirror_payload_closed") \
 X(MIRROR_PAYLOAD_READ_FAILED, "mirror_payload_read_failed") \
 X(MIRROR_NON_H264, "mirror_non_h264") \
 X(MIRROR_CODEC_H264, "mirror_codec_h264") \
 X(MIRROR_CODEC_H265, "mirror_codec_h265") \
 X(MIRROR_CODEC_REJECTED, "mirror_codec_rejected") \
 X(MIRROR_STOP_REQUESTED, "mirror_stop_requested") \
 X(RENDERER_ERROR, "renderer_error") \
 X(RENDERER_NEGOTIATION_ERROR, "renderer_negotiation_error") \
 X(RENDERER_DECODE_ERROR, "renderer_decode_error") \
 X(RENDERER_MISSING_CODEC, "renderer_missing_codec") \
 X(RENDERER_INVALID_VIDEO, "renderer_invalid_video") \
 X(RENDERER_DETAIL, "renderer_detail")
typedef enum {
#define PHONE_DIAGNOSTIC_ENUM(name, text) PHONE_DIAG_##name,
 PHONE_DIAGNOSTIC_EVENTS(PHONE_DIAGNOSTIC_ENUM)
 PHONE_MIRROR_DIAGNOSTIC_EVENTS(PHONE_DIAGNOSTIC_ENUM)
#undef PHONE_DIAGNOSTIC_ENUM
 PHONE_DIAG_COUNT
} phone_diagnostic_event;
