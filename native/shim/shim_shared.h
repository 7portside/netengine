// Shared memory layout between NetEngine.Core (writer) and shim.dll (reader).
// Byte offsets are mirrored in src/NetEngine.Core/Services/ShimChannel.cs.
#pragma once

#include <stdint.h>
#include <stddef.h>

#define NENG_SHIM_MAGIC 0x4E454E47u /* "NENG" */
#define NENG_SHIM_VERSION 1u
#define NENG_MODE_SYSTEM 0
#define NENG_MODE_BIND 1
#define NENG_MODE_BLOCK 2

#pragma pack(push, 8)
typedef struct NengShimShared
{
    uint32_t magic;               /*   0 */
    uint32_t version;             /*   4 */
    volatile LONG active;         /*   8 */
    volatile LONG mode;           /*  12: NENG_MODE_* */
    volatile LONG if_index_v4;    /*  16 */
    volatile LONG if_index_v6;    /*  20 */
    volatile LONG has_v4;         /*  24 */
    volatile LONG has_v6;         /*  28 */
    volatile LONG skip_local;     /*  32 */
    volatile LONG fail_closed;    /*  36 */
    volatile LONG bypass_vpn;     /*  40 */
    volatile LONG reserved0;      /*  44 */
    volatile LONG64 generation;   /*  48: seqlock, odd while a writer is updating */
    volatile LONG64 bind_count;   /*  56: sockets bound to an adapter */
    volatile LONG64 blocked_count;/*  64: operations refused by policy */
    volatile LONG64 last_bind_tick; /* 72: GetTickCount64 of the last bind (diagnostics) */
    volatile LONG64 heartbeat_tick; /* 80: GetTickCount64 of the last engine heartbeat (stale => System mode) */
    uint8_t pad[40];              /*  88..127 */
    wchar_t adapter_name[64];     /* 128..255 (128 bytes) */
    wchar_t adapter_guid[64];     /* 256..383 (128 bytes) */
    wchar_t rule_name[128];       /* 384..639 (256 bytes) */
} NengShimShared;
#pragma pack(pop)

static_assert(sizeof(NengShimShared) == 640, "NengShimShared layout changed: update ShimChannel.cs");
static_assert(offsetof(NengShimShared, adapter_name) == 128, "adapter_name offset");
static_assert(offsetof(NengShimShared, adapter_guid) == 256, "adapter_guid offset");
static_assert(offsetof(NengShimShared, rule_name) == 384, "rule_name offset");
