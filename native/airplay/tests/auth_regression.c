/* SPDX-License-Identifier: GPL-3.0-or-later
 * Call the actual upstream SETUP/auth parser without opening any socket. */
#include UXPLAY_RAOP_SOURCE_FILE

static void require(int condition, const char *message) {
    if (!condition) { fprintf(stderr, "auth assertion: %s\n", message); exit(3); }
}

static const char *test_password(void *unused, int *length) {
    (void) unused; *length = 6; return "123456";
}

static void reconnect_without_nonce(void) {
    raop_t receiver = {0};
    raop_conn_t connection = {0};
    receiver.logger = logger_init();
    logger_set_level(receiver.logger, LOGGER_ERR);
    receiver.callbacks.passwd = test_password;
    int new_key = 0;
    receiver.pairing = pairing_init_generate("synthetic-receiver", "", &new_key);
    require(receiver.pairing != NULL, "ephemeral pairing creation");
    connection.raop = &receiver;
    connection.session = pairing_session_init(receiver.pairing);
    require(connection.session != NULL, "pairing session creation");

    char *hash1 = get_md5("synthetic:raop:123456");
    char *hash2 = get_md5("SETUP:/synthetic");
    char digest_input[160];
    snprintf(digest_input, sizeof(digest_input), "%s:0123456789abcdef0123456789abcdef:%s", hash1, hash2);
    char *digest = get_md5(digest_input);
    free(hash1); free(hash2);
    char authorization[320];
    snprintf(authorization, sizeof(authorization), "Digest username=\"synthetic\", realm=\"raop\", nonce=\"0123456789abcdef0123456789abcdef\", uri=\"/synthetic\", response=\"%s\"", digest);
    free(digest);
    require(pairing_digest_verify("SETUP", authorization, "123456"), "cached credentials must have a valid digest");

    plist_t body = plist_new_dict();
    char iv[16] = {0}, key[72] = {0};
    plist_dict_set_item(body, "eiv", plist_new_data(iv, sizeof(iv)));
    plist_dict_set_item(body, "ekey", plist_new_data(key, sizeof(key)));
    plist_dict_set_item(body, "deviceID", plist_new_string("00:00:00:00:00:00"));
    char *binary = NULL;
    uint32_t binary_length = 0;
    plist_to_bin(body, &binary, &binary_length);
    plist_free(body);
    char header[650];
    int header_length = snprintf(header, sizeof(header), "SETUP /synthetic RTSP/1.0\r\nCSeq: 1\r\nAuthorization: %s\r\nContent-Type: application/x-apple-binary-plist\r\nContent-Length: %u\r\n\r\n", authorization, binary_length);
    http_request_t *request = http_request_init();
    http_request_add_data(request, header, (size_t) header_length);
    http_request_add_data(request, binary, binary_length);
    plist_mem_free(binary);
    require(http_request_is_complete(request) && !http_request_has_error(request), "synthetic SETUP parsing");
    http_response_t *response = http_response_create();
    http_response_init(response, "RTSP/1.0", 200, "OK");
    char *response_body = NULL;
    int response_length = 0;
    require(receiver.nonce == NULL, "fresh connection starts without a challenge");
    raop_handler_setup(&connection, request, response, &response_body, &response_length);
    http_response_finish(response, response_body, response_length);
    int length = 0;
    const char *data = http_response_get_data(response, &length);
    require(length > 12 && !strncmp(data, "RTSP/1.0 401", 12), "cached authorization must receive a new challenge");
    require(!connection.authenticated && receiver.nonce && strlen(receiver.nonce) == 32, "fresh nonce challenge");
    free(response_body); free(receiver.nonce);
    http_request_destroy(request); http_response_destroy(response);
    pairing_session_destroy(connection.session); pairing_destroy(receiver.pairing);
    logger_destroy(receiver.logger);
}

static void parser_inputs(void) {
    const char *valid = "Digest username=\"Mufasa\",realm=\"testrealm@host.com\",nonce=\"dcd98b7102dd2f0e8b11d0f600bfb0c093\",uri=\"/dir/index.html\",qop=auth,nc=00000001,cnonce=\"0a4f113b\",response=\"6629fae49393a05397450978507c4ef1\"";
    require(pairing_digest_verify("GET", valid, "Circle Of Life"), "RFC digest example remains supported");
    require(!pairing_digest_verify("GET", valid, "incorrect"), "wrong password rejected");
    const char *invalid[] = {
        "", "Digest", "Basic synthetic", "Digest username=\"synthetic\"",
        "Digest username=\"synthetic\",realm=\"raop\",nonce=\"x\",uri=\"/x\"",
        "Digest username=\"synthetic\",realm=\"raop\",nonce=\"x\",uri=\"/x\",qop=auth,response=\"00000000000000000000000000000000\"",
        "Digest username=\"synthetic\",realm=\"raop\",nonce=\"x\",uri=\"/x\",response=\"unterminated"
    };
    for (size_t i = 0; i < sizeof(invalid)/sizeof(invalid[0]); ++i)
        require(!pairing_digest_verify("SETUP", invalid[i], "123456"), "malformed digest must reject without crash");
    require(!pairing_digest_verify(NULL, valid, "123456"), "null method rejected");
    require(!pairing_digest_verify("SETUP", NULL, "123456"), "null header rejected");
    require(!pairing_digest_verify("SETUP", valid, NULL), "null password rejected");
}

int main(int argc, char **argv) {
#ifdef _WIN32
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    ntp_global_init();
#endif
    require(argc == 2, "specify parser or reconnect case");
    if (!strcmp(argv[1], "parser")) parser_inputs();
    else if (!strcmp(argv[1], "reconnect")) reconnect_without_nonce();
    else require(0, "unknown case");
    printf("passed %s\n", argv[1]);
    return 0;
}
