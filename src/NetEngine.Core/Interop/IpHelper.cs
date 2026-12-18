using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace NetEngine.Core.Interop;

/// <summary>Small wrappers around Winsock / IP Helper APIs used for interface-bound probes.</summary>
public static class IpHelper
{
    public const int IP_UNICAST_IF = 31;
    public const int IPV6_UNICAST_IF = 31;

    [DllImport("iphlpapi.dll")]
    private static extern uint GetBestInterfaceEx(IntPtr pDestAddr, out uint pdwBestIfIndex);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int setsockopt(IntPtr s, int level, int optname, ref uint optval, int optlen);

    /// <summary>Returns the interface index the system would use for a destination, or 0 on failure.</summary>
    public static int GetBestInterfaceIndex(IPAddress destination)
    {
        var size = 28;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            for (var i = 0; i < size; i++)
            {
                Marshal.WriteByte(buffer, i, 0);
            }

            if (destination.AddressFamily == AddressFamily.InterNetwork)
            {
                Marshal.WriteInt16(buffer, 0, (short)AddressFamily.InterNetwork);
                var bytes = destination.GetAddressBytes();
                Marshal.Copy(bytes, 0, buffer + 4, 4);
            }
            else if (destination.AddressFamily == AddressFamily.InterNetworkV6)
            {
                Marshal.WriteInt16(buffer, 0, (short)AddressFamily.InterNetworkV6);
                var bytes = destination.GetAddressBytes();
                Marshal.Copy(bytes, 0, buffer + 8, 16);
            }
            else
            {
                return 0;
            }

            return GetBestInterfaceEx(buffer, out var index) == 0 ? (int)index : 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Forces a socket to use the given interface. Winsock expects the interface index in network byte order.
    /// Must be called before connect/sendto. Pass 0 to restore the system route.
    /// </summary>
    public static void SetUnicastInterface(Socket socket, int interfaceIndex)
    {
        var isV6 = socket.AddressFamily == AddressFamily.InterNetworkV6;

        // Winsock quirk: IP_UNICAST_IF (IPv4) expects network byte order, while IPV6_UNICAST_IF expects host order.
        var value = isV6
            ? unchecked((uint)interfaceIndex)
            : unchecked((uint)IPAddress.HostToNetworkOrder(interfaceIndex));
        var level = isV6 ? (int)IPProtocols.IPv6 : (int)IPProtocols.IPv4;
        var option = isV6 ? IPV6_UNICAST_IF : IP_UNICAST_IF;

        if (setsockopt(socket.Handle, level, option, ref value, sizeof(uint)) != 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private enum IPProtocols
    {
        IPv4 = 0,
        IPv6 = 41,
    }
}
