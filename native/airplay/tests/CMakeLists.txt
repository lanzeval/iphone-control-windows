cmake_minimum_required(VERSION 3.21)
project(phone_pipe_test C CXX)
find_package(PkgConfig REQUIRED)
pkg_check_modules(GST REQUIRED IMPORTED_TARGET gstreamer-app-1.0)
add_executable(phone-pipe-test phone_pipe_test.c ../phone_pipe.c)
target_include_directories(phone-pipe-test PRIVATE ..)
target_link_libraries(phone-pipe-test PRIVATE PkgConfig::GST)
if(UXPLAY_SOURCE AND UXPLAY_BUILD)
    pkg_check_modules(RECEIVER REQUIRED IMPORTED_TARGET gstreamer-video-1.0 gstreamer-sdp-1.0 libplist-2.0 openssl)
    add_executable(renderer-boundary-test renderer_boundary.cpp)
    target_compile_features(renderer-boundary-test PRIVATE cxx_std_11)
    target_compile_definitions(renderer-boundary-test PRIVATE OPENSSL_API_COMPAT=0x10101000L "UXPLAY_SOURCE_FILE=\"${UXPLAY_SOURCE}/uxplay.cpp\"")
    target_link_libraries(renderer-boundary-test PRIVATE
        "${UXPLAY_BUILD}/renderers/librenderers.a" "${UXPLAY_BUILD}/lib/libairplay.a"
        "${UXPLAY_BUILD}/lib/playfair/libplayfair.a" "${UXPLAY_BUILD}/lib/mdnsd/libdnssd.a"
        "${UXPLAY_BUILD}/lib/llhttp/libllhttp.a"
        PkgConfig::GST PkgConfig::RECEIVER pthread wsock32 iphlpapi ws2_32)
    add_executable(auth-regression-test auth_regression.c)
    target_compile_definitions(auth-regression-test PRIVATE NOHOLD PLIST_210 PLIST_230 OPENSSL_API_COMPAT=0x10101000L "UXPLAY_RAOP_SOURCE_FILE=\"${UXPLAY_SOURCE}/lib/raop.c\"")
    target_link_libraries(auth-regression-test PRIVATE
        "${UXPLAY_BUILD}/lib/libairplay.a" "${UXPLAY_BUILD}/lib/playfair/libplayfair.a"
        "${UXPLAY_BUILD}/lib/mdnsd/libdnssd.a" "${UXPLAY_BUILD}/lib/llhttp/libllhttp.a"
        PkgConfig::RECEIVER pthread wsock32 iphlpapi ws2_32)
endif()
