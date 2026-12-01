cmake_minimum_required(VERSION 3.22.1)
project(tama_jni LANGUAGES CXX)

add_library(tama_core SHARED IMPORTED)
set_target_properties(tama_core PROPERTIES
    IMPORTED_LOCATION "${CMAKE_CURRENT_SOURCE_DIR}/../jniLibs/${ANDROID_ABI}/libtama_core.so"
)

add_library(tama_jni SHARED
    tama_jni.cpp
)

target_include_directories(tama_jni PRIVATE
    "${CMAKE_CURRENT_SOURCE_DIR}/include"
)

# Android 15+ 16KB ELF 页边界对齐
target_link_options(tama_jni PRIVATE "-Wl,-z,max-page-size=16384")

find_package(openssl REQUIRED CONFIG)
find_library(log-lib log)

target_link_libraries(tama_jni
    tama_core
    openssl::ssl
    openssl::crypto
    ${log-lib}
)
