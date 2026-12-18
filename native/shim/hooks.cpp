// Winsock hooks for shim.dll.
//
// Policy is driven by a seqlock-protected shared memory block written by NetEngine.Core.
// Every new socket / connect / datagram destination is classified as Internet, private LAN or
// always-local (loopback, link-local, multicast). Internet traffic bound to an adapter gets
// IP_UNICAST_IF / IPV6_UNICAST_IF, which forces egress through that interface even when a VPN
// owns the system default route.

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <winsock2.h>
#include <ws2tcpip.h>
#include <mswsock.h>
#include <windows.h>
#include <intsafe.h>

#include <cstdint>
#include <cstring>

#include "MinHook.h"
#include "hooks.h"
#include "shim_shared.h"

#ifndef IP_UNICAST_IF
#define IP_UNICAST_IF 31
#endif
#ifndef IPV6_UNICAST_IF
#define IPV6_UNICAST_IF 31
#endif

extern NengShimShared* volatile g_shared; // defined in dllmain.cpp

namespace
{
    enum class Outcome
    {
        Allow,
        Block,
    };

    enum class DestKind
    {
        Internet,
        PrivateLan,
        AlwaysLocal,
    };

    struct RouteSnapshot
    {
        LONG active;
        LONG mode;
        int ifV4;
        int ifV6;
        bool skipLocal;
        bool failClosed;
        bool bypassVpn;
    };

    // ---------------------------------------------------------------------
    // Function pointer typedefs
    // ---------------------------------------------------------------------
    typedef SOCKET(WSAAPI* SocketFn)(int af, int type, int protocol);
    typedef SOCKET(WSAAPI* WSASocketWFn)(int af, int type, int protocol, LPWSAPROTOCOL_INFOW lpProtocolInfo, GROUP g, DWORD dwFlags);
    typedef SOCKET(WSAAPI* WSASocketAFn)(int af, int type, int protocol, LPWSAPROTOCOL_INFOA lpProtocolInfo, GROUP g, DWORD dwFlags);
    typedef int(WSAAPI* ConnectFn)(SOCKET s, const struct sockaddr* name, int namelen);
    typedef int(WSAAPI* WSAConnectFn)(SOCKET s, const struct sockaddr* name, int namelen, LPWSABUF lpCallerData, LPWSABUF lpCalleeData, LPQOS lpSQOS, LPQOS lpGQOS);
    typedef int(WSAAPI* SendToFn)(SOCKET s, const char* buf, int len, int flags, const struct sockaddr* to, int tolen);
    typedef int(WSAAPI* WSASendToFn)(SOCKET s, LPWSABUF lpBuffers, DWORD dwBufferCount, LPDWORD lpNumberOfBytesSent, DWORD dwFlags, const struct sockaddr* lpTo, int iToLen, LPWSAOVERLAPPED lpOverlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE lpCompletionRoutine);
    typedef int(WSAAPI* WSASendMsgFn)(SOCKET s, LPWSAMSG lpMsg, DWORD dwFlags, LPDWORD lpNumberOfBytesSent, LPWSAOVERLAPPED lpOverlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE lpCompletionRoutine);
    typedef int(WSAAPI* ClosesocketFn)(SOCKET s);
    typedef int(WSAAPI* WSAIoctlFn)(SOCKET s, DWORD dwIoControlCode, LPVOID lpvInBuffer, DWORD cbInBuffer, LPVOID lpvOutBuffer, DWORD cbOutBuffer, LPDWORD lpcbBytesReturned, LPWSAOVERLAPPED lpOverlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE lpCompletionRoutine);
    typedef BOOL(PASCAL* ConnectExFn)(SOCKET s, const struct sockaddr* name, int namelen, PVOID lpSendBuffer, DWORD dwSendDataLength, LPDWORD lpdwBytesSent, LPOVERLAPPED lpOverlapped);
    typedef int(WSAAPI* WSAConnectByNameWFn)(SOCKET s, LPWSTR nodeName, LPWSTR serviceName, LPDWORD localAddressLength, LPSOCKADDR localAddress, LPDWORD remoteAddressLength, LPSOCKADDR remoteAddress, const struct timeval* timeout, LPWSAOVERLAPPED reserved);
    typedef int(WSAAPI* WSAConnectByNameAFn)(SOCKET s, LPSTR nodeName, LPSTR serviceName, LPDWORD localAddressLength, LPSOCKADDR localAddress, LPDWORD remoteAddressLength, LPSOCKADDR remoteAddress, const struct timeval* timeout, LPWSAOVERLAPPED reserved);
    typedef int(WSAAPI* WSAConnectByListFn)(SOCKET s, PSOCKET_ADDRESS_LIST socketAddress, LPDWORD localAddressLength, LPSOCKADDR localAddress, LPDWORD remoteAddressLength, LPSOCKADDR remoteAddress, const struct timeval* timeout, LPWSAOVERLAPPED reserved);

    SocketFn g_realSocket = nullptr;
    WSASocketWFn g_realWSASocketW = nullptr;
    WSASocketAFn g_realWSASocketA = nullptr;
    ConnectFn g_realConnect = nullptr;
    WSAConnectFn g_realWSAConnect = nullptr;
    SendToFn g_realSendTo = nullptr;
    WSASendToFn g_realWSASendTo = nullptr;
    WSASendMsgFn g_realWSASendMsg = nullptr;
    ClosesocketFn g_realClosesocket = nullptr;
    WSAIoctlFn g_realWSAIoctl = nullptr;
    ConnectExFn g_realConnectEx = nullptr;
    WSAConnectByNameWFn g_realConnectByNameW = nullptr;
    WSAConnectByNameAFn g_realConnectByNameA = nullptr;
    WSAConnectByListFn g_realConnectByList = nullptr;

    bool g_hooksInstalled = false;
    thread_local int t_hookDepth = 0;

    struct HookGuard
    {
        HookGuard() { ++t_hookDepth; }
        ~HookGuard() { --t_hookDepth; }
    };

    // ---------------------------------------------------------------------
    // Per-socket table: remembers which interface index we applied to a socket.
    // Key 0 = empty, key 1 = tombstone (valid Winsock handles are never 0/1).
    // ---------------------------------------------------------------------
    constexpr int kSlotCount = 8192;
    constexpr SOCKET kEmptyKey = 0;
    constexpr SOCKET kTombstoneKey = 1;

    struct SocketSlot
    {
        SOCKET key;
        LONG appliedIndex; // >0: bound to this interface, 0: default/unknown, -2: last setsockopt failed
    };

    SocketSlot g_slots[kSlotCount];
    SRWLOCK g_slotsLock = SRWLOCK_INIT;

    inline uint32_t HashSocket(SOCKET s)
    {
        return static_cast<uint32_t>((static_cast<uintptr_t>(s) >> 2) * 2654435761u) & (kSlotCount - 1);
    }

    LONG GetAppliedIndex(SOCKET s)
    {
        AcquireSRWLockShared(&g_slotsLock);
        LONG result = 0;
        const uint32_t start = HashSocket(s);
        for (int i = 0; i < kSlotCount; ++i)
        {
            const SocketSlot& slot = g_slots[(start + i) & (kSlotCount - 1)];
            if (slot.key == s)
            {
                result = slot.appliedIndex;
                break;
            }

            if (slot.key == kEmptyKey)
            {
                break;
            }
        }

        ReleaseSRWLockShared(&g_slotsLock);
        return result;
    }

    void RecordAppliedIndex(SOCKET s, LONG value)
    {
        AcquireSRWLockExclusive(&g_slotsLock);
        const uint32_t start = HashSocket(s);
        int firstTombstone = -1;
        for (int i = 0; i < kSlotCount; ++i)
        {
            const int index = (start + i) & (kSlotCount - 1);
            SocketSlot& slot = g_slots[index];
            if (slot.key == s)
            {
                slot.appliedIndex = value;
                ReleaseSRWLockExclusive(&g_slotsLock);
                return;
            }

            if (slot.key == kTombstoneKey && firstTombstone < 0)
            {
                firstTombstone = index;
            }

            if (slot.key == kEmptyKey)
            {
                const int target = firstTombstone >= 0 ? firstTombstone : index;
                g_slots[target].key = s;
                g_slots[target].appliedIndex = value;
                ReleaseSRWLockExclusive(&g_slotsLock);
                return;
            }
        }

        // Table is full: tracking is best effort, policy still applies.
        ReleaseSRWLockExclusive(&g_slotsLock);
    }

    void EraseSocket(SOCKET s)
    {
        AcquireSRWLockExclusive(&g_slotsLock);
        const uint32_t start = HashSocket(s);
        for (int i = 0; i < kSlotCount; ++i)
        {
            SocketSlot& slot = g_slots[(start + i) & (kSlotCount - 1)];
            if (slot.key == s)
            {
                slot.key = kTombstoneKey;
                slot.appliedIndex = 0;
                break;
            }

            if (slot.key == kEmptyKey)
            {
                break;
            }
        }

        ReleaseSRWLockExclusive(&g_slotsLock);
    }

    // ---------------------------------------------------------------------
    // Shared route state
    // ---------------------------------------------------------------------
    bool ReadRoute(RouteSnapshot* out)
    {
        NengShimShared* sh = g_shared;
        if (sh == nullptr)
        {
            return false;
        }

        for (int attempt = 0; attempt < 16; ++attempt)
        {
            const LONG64 g1 = sh->generation;
            if (g1 & 1)
            {
                YieldProcessor();
                continue;
            }

            MemoryBarrier();
            if (sh->magic != NENG_SHIM_MAGIC || sh->version != NENG_SHIM_VERSION)
            {
                return false;
            }

            RouteSnapshot tmp;
            tmp.active = sh->active;
            tmp.mode = sh->mode;
            tmp.ifV4 = static_cast<int>(sh->if_index_v4);
            tmp.ifV6 = static_cast<int>(sh->if_index_v6);
            tmp.skipLocal = sh->skip_local != 0;
            tmp.failClosed = sh->fail_closed != 0;
            tmp.bypassVpn = sh->bypass_vpn != 0;
            const LONG64 heartbeat = sh->heartbeat_tick;
            MemoryBarrier();

            const LONG64 g2 = sh->generation;
            if (g1 == g2)
            {
                // If the engine crashes or is killed, heartbeats stop. Never leave sockets pinned
                // to a stale policy: fall back to the system route until a fresh heartbeat arrives.
                const LONG64 now = static_cast<LONG64>(GetTickCount64());
                if (heartbeat <= 0 || now - heartbeat > 5000 || heartbeat > now + 1000)
                {
                    tmp.active = 0;
                    tmp.mode = NENG_MODE_SYSTEM;
                }

                *out = tmp;
                return true;
            }

            YieldProcessor();
        }

        return false;
    }

    void BumpBindCount()
    {
        NengShimShared* sh = g_shared;
        if (sh != nullptr)
        {
            InterlockedIncrement64(&sh->bind_count);
            sh->last_bind_tick = static_cast<LONG64>(GetTickCount64());
        }
    }

    void BumpBlockedCount()
    {
        NengShimShared* sh = g_shared;
        if (sh != nullptr)
        {
            InterlockedIncrement64(&sh->blocked_count);
        }
    }

    // ---------------------------------------------------------------------
    // Interface binding helpers
    // ---------------------------------------------------------------------
    bool SetSocketInterface(SOCKET s, int family, int index)
    {
        if (family == AF_INET)
        {
            // IPv4 option expects network byte order.
            u_long value = htonl(static_cast<u_long>(index));
            return setsockopt(s, IPPROTO_IP, IP_UNICAST_IF, reinterpret_cast<const char*>(&value), sizeof(value)) == 0;
        }

        if (family == AF_INET6)
        {
            // IPv6 option expects host byte order (tested on Windows 10/11).
            DWORD value = static_cast<DWORD>(index);
            return setsockopt(s, IPPROTO_IPV6, IPV6_UNICAST_IF, reinterpret_cast<const char*>(&value), sizeof(value)) == 0;
        }

        return false;
    }

    void ClearBindingIfAny(SOCKET s, int family)
    {
        if (family != AF_INET && family != AF_INET6)
        {
            return;
        }

        const LONG applied = GetAppliedIndex(s);
        if (applied > 0)
        {
            if (SetSocketInterface(s, family, 0))
            {
                RecordAppliedIndex(s, 0);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Destination classification
    // ---------------------------------------------------------------------
    bool IsPrivateV4(const unsigned char* b)
    {
        return b[0] == 10 ||
               (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }

    DestKind ClassifyV4(const unsigned char* b)
    {
        if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] == 255 || b[0] >= 224)
        {
            return b[0] == 10 ? DestKind::PrivateLan : DestKind::AlwaysLocal;
        }

        if (b[0] == 169 && b[1] == 254)
        {
            return DestKind::AlwaysLocal; // link-local / APIPA
        }

        if (b[0] == 192 && b[1] == 0 && b[2] == 0)
        {
            return DestKind::AlwaysLocal; // 192.0.0.0/24 protocol assignments
        }

        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
        {
            return DestKind::Internet; // carrier-grade NAT (mobile networks) is not a local LAN
        }

        if (IsPrivateV4(b))
        {
            return DestKind::PrivateLan;
        }

        return DestKind::Internet;
    }

    DestKind ClassifyV6(const unsigned char* b)
    {
        bool allZero = true;
        for (int i = 0; i < 16; ++i)
        {
            if (b[i] != 0)
            {
                allZero = false;
                break;
            }
        }

        if (allZero)
        {
            return DestKind::AlwaysLocal; // unspecified
        }

        bool loopback = true;
        for (int i = 0; i < 15; ++i)
        {
            if (b[i] != 0)
            {
                loopback = false;
                break;
            }
        }

        if (loopback && b[15] == 1)
        {
            return DestKind::AlwaysLocal;
        }

        if (b[0] == 0xff)
        {
            return DestKind::AlwaysLocal; // multicast
        }

        if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80)
        {
            return DestKind::AlwaysLocal; // link-local fe80::/10
        }

        // IPv4-mapped ::ffff:a.b.c.d
        bool mappedPrefix = true;
        for (int i = 0; i < 10; ++i)
        {
            if (b[i] != 0)
            {
                mappedPrefix = false;
                break;
            }
        }

        if (mappedPrefix && b[10] == 0xff && b[11] == 0xff)
        {
            return ClassifyV4(b + 12);
        }

        // Deprecated IPv4-compatible ::a.b.c.d
        if (mappedPrefix && b[10] == 0 && b[11] == 0)
        {
            return ClassifyV4(b + 12);
        }

        // Unique local fc00::/7 and deprecated site-local fec0::/10.
        if ((b[0] & 0xfe) == 0xfc || (b[0] == 0xfe && (b[1] & 0xc0) == 0xc0))
        {
            return DestKind::PrivateLan;
        }

        return DestKind::Internet;
    }

    DestKind ClassifyAddress(const struct sockaddr* addr, int length, bool skipLocal)
    {
        (void)skipLocal;
        if (addr == nullptr || length < static_cast<int>(sizeof(ADDRESS_FAMILY)))
        {
            return DestKind::Internet;
        }

        if (addr->sa_family == AF_INET)
        {
            if (length < static_cast<int>(sizeof(SOCKADDR_IN)))
            {
                return DestKind::Internet;
            }

            const SOCKADDR_IN* sin = reinterpret_cast<const SOCKADDR_IN*>(addr);
            const unsigned char* b = reinterpret_cast<const unsigned char*>(&sin->sin_addr.S_un.S_addr);
            return ClassifyV4(b);
        }

        if (addr->sa_family == AF_INET6)
        {
            if (length < static_cast<int>(sizeof(SOCKADDR_IN6)))
            {
                return DestKind::Internet;
            }

            const SOCKADDR_IN6* sin6 = reinterpret_cast<const SOCKADDR_IN6*>(addr);
            return ClassifyV6(sin6->sin6_addr.u.Byte);
        }

        return DestKind::AlwaysLocal; // non-IP families are not ours to route
    }

    // Core policy decision. `kind` describes the destination; `family` is AF_INET or AF_INET6.
    Outcome ApplyPolicyByKind(SOCKET s, int family, DestKind kind)
    {
        RouteSnapshot route;
        if (!ReadRoute(&route))
        {
            return Outcome::Allow;
        }

        if (route.active == 0 || route.mode == NENG_MODE_SYSTEM)
        {
            ClearBindingIfAny(s, family);
            return Outcome::Allow;
        }

        if (route.mode == NENG_MODE_BLOCK)
        {
            if (kind == DestKind::AlwaysLocal)
            {
                ClearBindingIfAny(s, family);
                return Outcome::Allow;
            }

            BumpBlockedCount();
            return Outcome::Block;
        }

        // NENG_MODE_BIND
        if (kind == DestKind::AlwaysLocal || (kind == DestKind::PrivateLan && route.skipLocal))
        {
            ClearBindingIfAny(s, family);
            return Outcome::Allow;
        }

        if (family != AF_INET && family != AF_INET6)
        {
            ClearBindingIfAny(s, family);
            return Outcome::Allow;
        }

        const int index = family == AF_INET6 ? route.ifV6 : route.ifV4;
        if (index <= 0)
        {
            ClearBindingIfAny(s, family);
            if (route.failClosed)
            {
                BumpBlockedCount();
                return Outcome::Block;
            }

            return Outcome::Allow;
        }

        if (GetAppliedIndex(s) != index)
        {
            if (!SetSocketInterface(s, family, index))
            {
                RecordAppliedIndex(s, -2);
                if (route.failClosed)
                {
                    BumpBlockedCount();
                    return Outcome::Block;
                }

                return Outcome::Allow;
            }

            RecordAppliedIndex(s, index);
            BumpBindCount();
        }

        return Outcome::Allow;
    }

    Outcome ApplyPolicyForAddress(SOCKET s, const struct sockaddr* addr, int length)
    {
        RouteSnapshot route;
        if (!ReadRoute(&route))
        {
            return Outcome::Allow;
        }

        const int family = (addr != nullptr && length >= static_cast<int>(sizeof(ADDRESS_FAMILY)))
                               ? static_cast<int>(addr->sa_family)
                               : AF_UNSPEC;
        const DestKind kind = ClassifyAddress(addr, length, route.skipLocal);
        return ApplyPolicyByKind(s, family, kind);
    }

    int SocketFamilyOf(SOCKET s)
    {
        SOCKADDR_STORAGE storage;
        int length = sizeof(storage);
        ZeroMemory(&storage, sizeof(storage));
        if (getsockname(s, reinterpret_cast<sockaddr*>(&storage), &length) == 0)
        {
            return storage.ss_family;
        }

        return AF_UNSPEC;
    }

    // Called right after socket()/WSASocket*() succeeds. Binding eagerly makes even ConnectEx
    // pointers that the application cached before our injection go through the chosen adapter.
    void BindNewSocket(SOCKET s, int af)
    {
        if (s == INVALID_SOCKET || (af != AF_INET && af != AF_INET6))
        {
            return;
        }

        RouteSnapshot route;
        if (!ReadRoute(&route) || route.active == 0 || route.mode != NENG_MODE_BIND)
        {
            return;
        }

        const int index = af == AF_INET6 ? route.ifV6 : route.ifV4;
        if (index <= 0)
        {
            return;
        }

        if (SetSocketInterface(s, af, index))
        {
            RecordAppliedIndex(s, index);
            BumpBindCount();
        }
    }

    // ---------------------------------------------------------------------
    // Hooks
    // ---------------------------------------------------------------------
    SOCKET WSAAPI Hook_socket(int af, int type, int protocol)
    {
        if (t_hookDepth > 0)
        {
            return g_realSocket(af, type, protocol);
        }

        HookGuard guard;
        const SOCKET s = g_realSocket(af, type, protocol);
        BindNewSocket(s, af);
        return s;
    }

    SOCKET WSAAPI Hook_WSASocketW(int af, int type, int protocol, LPWSAPROTOCOL_INFOW info, GROUP g, DWORD flags)
    {
        if (t_hookDepth > 0)
        {
            return g_realWSASocketW(af, type, protocol, info, g, flags);
        }

        HookGuard guard;
        const SOCKET s = g_realWSASocketW(af, type, protocol, info, g, flags);
        BindNewSocket(s, af);
        return s;
    }

    SOCKET WSAAPI Hook_WSASocketA(int af, int type, int protocol, LPWSAPROTOCOL_INFOA info, GROUP g, DWORD flags)
    {
        if (t_hookDepth > 0)
        {
            return g_realWSASocketA(af, type, protocol, info, g, flags);
        }

        HookGuard guard;
        const SOCKET s = g_realWSASocketA(af, type, protocol, info, g, flags);
        BindNewSocket(s, af);
        return s;
    }

    int WSAAPI Hook_connect(SOCKET s, const struct sockaddr* name, int namelen)
    {
        if (t_hookDepth > 0)
        {
            return g_realConnect(s, name, namelen);
        }

        HookGuard guard;
        if (name != nullptr && ApplyPolicyForAddress(s, name, namelen) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return SOCKET_ERROR;
        }

        return g_realConnect(s, name, namelen);
    }

    int WSAAPI Hook_WSAConnect(SOCKET s, const struct sockaddr* name, int namelen, LPWSABUF callerData, LPWSABUF calleeData, LPQOS sqos, LPQOS gqos)
    {
        if (t_hookDepth > 0)
        {
            return g_realWSAConnect(s, name, namelen, callerData, calleeData, sqos, gqos);
        }

        HookGuard guard;
        if (name != nullptr && ApplyPolicyForAddress(s, name, namelen) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return SOCKET_ERROR;
        }

        return g_realWSAConnect(s, name, namelen, callerData, calleeData, sqos, gqos);
    }

    int WSAAPI Hook_sendto(SOCKET s, const char* buf, int len, int flags, const struct sockaddr* to, int tolen)
    {
        if (t_hookDepth > 0)
        {
            return g_realSendTo(s, buf, len, flags, to, tolen);
        }

        HookGuard guard;
        if (to != nullptr && tolen > 0 && ApplyPolicyForAddress(s, to, tolen) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return SOCKET_ERROR;
        }

        return g_realSendTo(s, buf, len, flags, to, tolen);
    }

    int WSAAPI Hook_WSASendTo(SOCKET s, LPWSABUF buffers, DWORD bufferCount, LPDWORD bytesSent, DWORD flags, const struct sockaddr* to, int tolen, LPWSAOVERLAPPED overlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE completion)
    {
        if (t_hookDepth > 0)
        {
            return g_realWSASendTo(s, buffers, bufferCount, bytesSent, flags, to, tolen, overlapped, completion);
        }

        HookGuard guard;
        if (to != nullptr && tolen > 0 && ApplyPolicyForAddress(s, to, tolen) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return SOCKET_ERROR;
        }

        return g_realWSASendTo(s, buffers, bufferCount, bytesSent, flags, to, tolen, overlapped, completion);
    }

    int WSAAPI Hook_WSASendMsg(SOCKET s, LPWSAMSG msg, DWORD flags, LPDWORD bytesSent, LPWSAOVERLAPPED overlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE completion)
    {
        if (t_hookDepth > 0)
        {
            return g_realWSASendMsg(s, msg, flags, bytesSent, overlapped, completion);
        }

        HookGuard guard;
        if (msg != nullptr && msg->name != nullptr && msg->namelen > 0)
        {
            if (ApplyPolicyForAddress(s, msg->name, static_cast<int>(msg->namelen)) == Outcome::Block)
            {
                WSASetLastError(WSAENETUNREACH);
                return SOCKET_ERROR;
            }
        }

        return g_realWSASendMsg(s, msg, flags, bytesSent, overlapped, completion);
    }

    int WSAAPI Hook_closesocket(SOCKET s)
    {
        EraseSocket(s);
        return g_realClosesocket(s);
    }

    BOOL PASCAL Hook_ConnectEx(SOCKET s, const struct sockaddr* name, int namelen, PVOID sendBuffer, DWORD sendDataLength, LPDWORD bytesSent, LPOVERLAPPED overlapped)
    {
        if (g_realConnectEx == nullptr)
        {
            WSASetLastError(WSAEOPNOTSUPP);
            return FALSE;
        }

        if (t_hookDepth > 0)
        {
            return g_realConnectEx(s, name, namelen, sendBuffer, sendDataLength, bytesSent, overlapped);
        }

        HookGuard guard;
        if (name != nullptr && ApplyPolicyForAddress(s, name, namelen) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return FALSE;
        }

        return g_realConnectEx(s, name, namelen, sendBuffer, sendDataLength, bytesSent, overlapped);
    }

    int WSAAPI Hook_WSAConnectByNameW(SOCKET s, LPWSTR nodeName, LPWSTR serviceName, LPDWORD localAddressLength, LPSOCKADDR localAddress, LPDWORD remoteAddressLength, LPSOCKADDR remoteAddress, const struct timeval* timeout, LPWSAOVERLAPPED reserved)
    {
        if (t_hookDepth > 0)
        {
            return g_realConnectByNameW(s, nodeName, serviceName, localAddressLength, localAddress, remoteAddressLength, remoteAddress, timeout, reserved);
        }

        HookGuard guard;
        const int family = SocketFamilyOf(s);
        if (ApplyPolicyByKind(s, family, DestKind::Internet) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return SOCKET_ERROR;
        }

        return g_realConnectByNameW(s, nodeName, serviceName, localAddressLength, localAddress, remoteAddressLength, remoteAddress, timeout, reserved);
    }

    int WSAAPI Hook_WSAConnectByNameA(SOCKET s, LPSTR nodeName, LPSTR serviceName, LPDWORD localAddressLength, LPSOCKADDR localAddress, LPDWORD remoteAddressLength, LPSOCKADDR remoteAddress, const struct timeval* timeout, LPWSAOVERLAPPED reserved)
    {
        if (t_hookDepth > 0)
        {
            return g_realConnectByNameA(s, nodeName, serviceName, localAddressLength, localAddress, remoteAddressLength, remoteAddress, timeout, reserved);
        }

        HookGuard guard;
        const int family = SocketFamilyOf(s);
        if (ApplyPolicyByKind(s, family, DestKind::Internet) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return SOCKET_ERROR;
        }

        return g_realConnectByNameA(s, nodeName, serviceName, localAddressLength, localAddress, remoteAddressLength, remoteAddress, timeout, reserved);
    }

    int WSAAPI Hook_WSAConnectByList(SOCKET s, PSOCKET_ADDRESS_LIST list, LPDWORD localAddressLength, LPSOCKADDR localAddress, LPDWORD remoteAddressLength, LPSOCKADDR remoteAddress, const struct timeval* timeout, LPWSAOVERLAPPED reserved)
    {
        if (t_hookDepth > 0)
        {
            return g_realConnectByList(s, list, localAddressLength, localAddress, remoteAddressLength, remoteAddress, timeout, reserved);
        }

        HookGuard guard;
        const int family = SocketFamilyOf(s);
        if (ApplyPolicyByKind(s, family, DestKind::Internet) == Outcome::Block)
        {
            WSASetLastError(WSAENETUNREACH);
            return SOCKET_ERROR;
        }

        return g_realConnectByList(s, list, localAddressLength, localAddress, remoteAddressLength, remoteAddress, timeout, reserved);
    }

    // GUID {25a207b9-ddf3-4660-8ee9-76e58c74063e}
    const GUID kConnectExGuid = {0x25a207b9, 0xddf3, 0x4660, {0x8e, 0xe9, 0x76, 0xe5, 0x8c, 0x74, 0x06, 0x3e}};

    int WSAAPI Hook_WSAIoctl(SOCKET s, DWORD code, LPVOID inBuffer, DWORD inSize, LPVOID outBuffer, DWORD outSize, LPDWORD bytesReturned, LPWSAOVERLAPPED overlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE completion)
    {
        if (t_hookDepth > 0)
        {
            return g_realWSAIoctl(s, code, inBuffer, inSize, outBuffer, outSize, bytesReturned, overlapped, completion);
        }

        HookGuard guard;
        if (code == SIO_GET_EXTENSION_FUNCTION_POINTER &&
            inBuffer != nullptr && inSize == sizeof(GUID) &&
            std::memcmp(inBuffer, &kConnectExGuid, sizeof(GUID)) == 0 &&
            overlapped == nullptr && completion == nullptr &&
            outBuffer != nullptr && outSize >= sizeof(void*))
        {
            LPVOID realPointer = nullptr;
            DWORD realBytes = 0;
            const int rc = g_realWSAIoctl(s, code, inBuffer, inSize, &realPointer, sizeof(realPointer), &realBytes, nullptr, nullptr);
            if (rc == 0 && realPointer != nullptr)
            {
                g_realConnectEx = reinterpret_cast<ConnectExFn>(realPointer);
                void* wrapper = reinterpret_cast<void*>(&Hook_ConnectEx);
                std::memcpy(outBuffer, &wrapper, sizeof(wrapper));
                if (bytesReturned != nullptr)
                {
                    *bytesReturned = static_cast<DWORD>(sizeof(wrapper));
                }

                return 0;
            }

            return rc;
        }

        return g_realWSAIoctl(s, code, inBuffer, inSize, outBuffer, outSize, bytesReturned, overlapped, completion);
    }

    // ---------------------------------------------------------------------
    // Installation
    // ---------------------------------------------------------------------
    bool AddRequired(const char* name, LPVOID detour, LPVOID* original)
    {
        const MH_STATUS status = MH_CreateHookApi(L"ws2_32.dll", name, detour, original);
        return status == MH_OK;
    }

    void AddOptional(const char* name, LPVOID detour, LPVOID* original)
    {
        // If the export does not exist, MinHook returns MH_ERROR_FUNCTION_NOT_FOUND and leaves
        // the original pointer untouched; the corresponding wrapper is then never reached.
        const MH_STATUS status = MH_CreateHookApi(L"ws2_32.dll", name, detour, original);
        (void)status;
    }
}

int NetEngineInstallHooks()
{
    if (g_hooksInstalled)
    {
        return 0;
    }

    if (LoadLibraryW(L"ws2_32.dll") == nullptr)
    {
        return 20;
    }

    const MH_STATUS initStatus = MH_Initialize();
    if (initStatus != MH_OK && initStatus != MH_ERROR_ALREADY_INITIALIZED)
    {
        return 21;
    }

    bool ok = true;
    ok = AddRequired("socket", reinterpret_cast<LPVOID>(&Hook_socket), reinterpret_cast<LPVOID*>(&g_realSocket)) && ok;
    ok = AddRequired("WSASocketW", reinterpret_cast<LPVOID>(&Hook_WSASocketW), reinterpret_cast<LPVOID*>(&g_realWSASocketW)) && ok;
    ok = AddRequired("connect", reinterpret_cast<LPVOID>(&Hook_connect), reinterpret_cast<LPVOID*>(&g_realConnect)) && ok;
    ok = AddRequired("WSAConnect", reinterpret_cast<LPVOID>(&Hook_WSAConnect), reinterpret_cast<LPVOID*>(&g_realWSAConnect)) && ok;
    ok = AddRequired("sendto", reinterpret_cast<LPVOID>(&Hook_sendto), reinterpret_cast<LPVOID*>(&g_realSendTo)) && ok;
    ok = AddRequired("WSASendTo", reinterpret_cast<LPVOID>(&Hook_WSASendTo), reinterpret_cast<LPVOID*>(&g_realWSASendTo)) && ok;
    ok = AddRequired("closesocket", reinterpret_cast<LPVOID>(&Hook_closesocket), reinterpret_cast<LPVOID*>(&g_realClosesocket)) && ok;
    ok = AddRequired("WSAIoctl", reinterpret_cast<LPVOID>(&Hook_WSAIoctl), reinterpret_cast<LPVOID*>(&g_realWSAIoctl)) && ok;

    if (!ok)
    {
        return 22;
    }

    // Optional exports (not every Windows version / Winsock provider has all of them).
    AddOptional("WSASocketA", reinterpret_cast<LPVOID>(&Hook_WSASocketA), reinterpret_cast<LPVOID*>(&g_realWSASocketA));
    AddOptional("WSASendMsg", reinterpret_cast<LPVOID>(&Hook_WSASendMsg), reinterpret_cast<LPVOID*>(&g_realWSASendMsg));
    AddOptional("WSAConnectByNameW", reinterpret_cast<LPVOID>(&Hook_WSAConnectByNameW), reinterpret_cast<LPVOID*>(&g_realConnectByNameW));
    AddOptional("WSAConnectByNameA", reinterpret_cast<LPVOID>(&Hook_WSAConnectByNameA), reinterpret_cast<LPVOID*>(&g_realConnectByNameA));
    AddOptional("WSAConnectByList", reinterpret_cast<LPVOID>(&Hook_WSAConnectByList), reinterpret_cast<LPVOID*>(&g_realConnectByList));

    const MH_STATUS enableStatus = MH_EnableHook(MH_ALL_HOOKS);
    if (enableStatus != MH_OK)
    {
        return 23;
    }

    g_hooksInstalled = true;
    return 0;
}

void NetEngineOnSharedMemoryChanged()
{
    // Called after g_shared was updated. Nothing else to do: hooks read the pointer on every call.
}
