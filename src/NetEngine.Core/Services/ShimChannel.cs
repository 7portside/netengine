using System.IO.MemoryMappedFiles;
using System.Text;
using NetEngine.Core.Models;

namespace NetEngine.Core.Services;

/// <summary>
/// Writer side of the shared memory block that the injected native shim reads.
/// The byte layout must match native/shim/shim_shared.h.
/// </summary>
public sealed class ShimChannel : IDisposable
{
    public const int MapSize = 4096;
    public const int OffMagic = 0;
    public const int OffVersion = 4;
    public const int OffActive = 8;
    public const int OffMode = 12;
    public const int OffIfIndexV4 = 16;
    public const int OffIfIndexV6 = 20;
    public const int OffHasV4 = 24;
    public const int OffHasV6 = 28;
    public const int OffSkipLocal = 32;
    public const int OffFailClosed = 36;
    public const int OffBypassVpn = 40;
    public const int OffReserved = 44;
    public const int OffGeneration = 48;
    public const int OffBindCount = 56;
    public const int OffBlockedCount = 64;
    public const int OffLastBindTick = 72;
    public const int OffHeartbeatTick = 80;
    public const int OffAdapterName = 128;
    public const int HeartbeatTimeoutMs = 5000;
    public const int OffAdapterGuid = 256;
    public const int OffRuleName = 384;
    public const int AdapterNameChars = 64;
    public const int AdapterGuidChars = 64;
    public const int RuleNameChars = 128;
    public const uint Magic = 0x4E454E47; // "NENG"
    public const uint Version = 1;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _accessor;
    private readonly object _writeLock = new();
    private long _generation;
    private bool _disposed;

    public string Name { get; }

    private ShimChannel(string name, MemoryMappedFile file, MemoryMappedViewAccessor accessor)
    {
        Name = name;
        _file = file;
        _accessor = accessor;
        _generation = accessor.ReadInt64(OffGeneration);
    }

    public static ShimChannel CreateOrOpen(string name)
    {
        var file = MemoryMappedFile.CreateOrOpen(name, MapSize, MemoryMappedFileAccess.ReadWrite);
        var accessor = file.CreateViewAccessor(0, MapSize, MemoryMappedFileAccess.ReadWrite);
        var channel = new ShimChannel(name, file, accessor);
        channel.InitializeHeader();
        return channel;
    }

    private void InitializeHeader()
    {
        _accessor.Write(OffMagic, Magic);
        _accessor.Write(OffVersion, Version);
    }

    /// <summary>
    /// Publishes a complete route state. The writer increments generation to an odd value first,
    /// writes all fields, then increments it again to an even value (seqlock for the native reader).
    /// </summary>
    public void Write(bool active, ShimMode mode, ResolvedRoute? route, bool skipLocal, bool failClosed, bool bypassVpn, string ruleName, int? forceIfIndexV4 = null, int? forceIfIndexV6 = null)
    {
        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _generation++;
            _accessor.Write(OffGeneration, _generation);

            var bind = mode == ShimMode.Bind && active;
            _accessor.Write(OffActive, active ? 1 : 0);
            _accessor.Write(OffMode, (int)mode);
            _accessor.Write(OffIfIndexV4, bind ? (forceIfIndexV4 ?? route?.IfIndexV4 ?? 0) : 0);
            _accessor.Write(OffIfIndexV6, bind ? (forceIfIndexV6 ?? route?.IfIndexV6 ?? 0) : 0);
            _accessor.Write(OffHasV4, bind && (route?.HasV4 ?? true) ? 1 : 0);
            _accessor.Write(OffHasV6, bind && (route?.HasV6 ?? false) ? 1 : 0);
            _accessor.Write(OffSkipLocal, skipLocal ? 1 : 0);
            _accessor.Write(OffFailClosed, failClosed ? 1 : 0);
            _accessor.Write(OffBypassVpn, bypassVpn ? 1 : 0);
            _accessor.Write(OffReserved, 0);
            _accessor.Write(OffHeartbeatTick, Environment.TickCount64);

            WriteString(OffAdapterName, AdapterNameChars, route?.AdapterName ?? string.Empty);
            WriteString(OffAdapterGuid, AdapterGuidChars, route?.AdapterId ?? string.Empty);
            WriteString(OffRuleName, RuleNameChars, ruleName);

            _generation++;
            _accessor.Write(OffGeneration, _generation);
        }
    }

    public (long Bound, long Blocked) ReadCounters()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return (0, 0);
            }

            return (_accessor.ReadInt64(OffBindCount), _accessor.ReadInt64(OffBlockedCount));
        }
    }

    /// <summary>
    /// Keeps the shim's liveness check satisfied. If NetEngine crashes or is killed, heartbeats stop and
    /// the shim falls back to the system route within HeartbeatTimeoutMs instead of pinning sockets forever.
    /// </summary>
    public void TouchHeartbeat()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _accessor.Write(OffHeartbeatTick, Environment.TickCount64);
        }
    }

    private void WriteString(int offset, int capacityChars, string value)
    {
        var buffer = new char[capacityChars];
        var len = Math.Min(value.Length, capacityChars - 1);
        for (var i = 0; i < len; i++)
        {
            buffer[i] = value[i] == '\0' ? ' ' : value[i];
        }

        _accessor.WriteArray(offset, buffer, 0, capacityChars);
    }

    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _accessor.Dispose();
            _file.Dispose();
        }
    }
}
