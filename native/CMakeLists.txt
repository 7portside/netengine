cmake_minimum_required(VERSION 3.20)
project(NetEngineNative LANGUAGES C CXX)

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Static CRT so the shim and injector have no Visual C++ redistributable dependency.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

if(CMAKE_SIZEOF_VOID_P EQUAL 8)
    set(NENG_ARCH "x64")
else()
    set(NENG_ARCH "x86")
endif()

# All runtime binaries land in artifacts/native/<arch>/ so the app and tests can find them.
set(NENG_OUT_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../artifacts/native/${NENG_ARCH}" CACHE PATH "NetEngine native runtime output" FORCE)
file(MAKE_DIRECTORY "${NENG_OUT_DIR}")

function(neng_set_output_dirs target)
    foreach(cfg DEBUG RELEASE RELWITHDEBINFO MINSIZEREL)
        set_target_properties(${target} PROPERTIES
            RUNTIME_OUTPUT_DIRECTORY_${cfg} "${NENG_OUT_DIR}"
            LIBRARY_OUTPUT_DIRECTORY_${cfg} "${NENG_OUT_DIR}")
    endforeach()
endfunction()

if(MSVC)
    add_compile_options(/utf-8 /MP)
    add_compile_definitions(_CRT_SECURE_NO_WARNINGS WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE)
endif()

# ---- MinHook (vendored, BSD-2-Clause) ----
set(MINHOOK_DIR "${CMAKE_CURRENT_SOURCE_DIR}/third_party/minhook")
add_library(minhook STATIC
    "${MINHOOK_DIR}/buffer.c"
    "${MINHOOK_DIR}/hook.c"
    "${MINHOOK_DIR}/trampoline.c"
    "${MINHOOK_DIR}/hde/hde32.c"
    "${MINHOOK_DIR}/hde/hde64.c"
)
target_include_directories(minhook
    PUBLIC "${MINHOOK_DIR}/include" "${MINHOOK_DIR}"
    PRIVATE "${MINHOOK_DIR}/hde"
)
if(MSVC)
    target_compile_options(minhook PRIVATE /W1)
endif()

# ---- shim.dll ----
add_library(shim SHARED
    shim/dllmain.cpp
    shim/hooks.cpp
)
target_include_directories(shim PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/shim")
target_link_libraries(shim PRIVATE minhook ws2_32)
set_target_properties(shim PROPERTIES OUTPUT_NAME "shim" PREFIX "")
neng_set_output_dirs(shim)

# ---- ne-inject.exe ----
add_executable(ne-inject injector/injector.cpp)
set_target_properties(ne-inject PROPERTIES OUTPUT_NAME "ne-inject")
neng_set_output_dirs(ne-inject)
