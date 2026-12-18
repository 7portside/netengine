using System.Net.NetworkInformation;
using NetEngine.Core.Models;

namespace NetEngine.Core.Routing;

/// <summary>Classifies adapters using their type, name, description and user supplied VPN patterns.</summary>
public static class AdapterClassifier
{
    private static readonly string[] TetherPatterns =
    {
        "rndis", "remote ndis", "usb ethernet", "usb tether", "iphone usb", "apple mobile device ethernet",
        "android usb", "samsung android", "pixel", "tether", "mobile device ethernet",
    };

    private static readonly string[] VirtualPatterns =
    {
        "wan miniport", "kernel debug", "teredo", "6to4", "ip-https", "pseudo-interface",
        "isatap", "bluetooth device (personal area network)", "hyper-v virtual", "vmware virtual",
        "virtualbox host-only", "npcap loopback", "microsoft wi-fi direct virtual adapter",
        "microsoft kernel debug network adapter", "wi-fi direct virtual adapter",
    };

    // NDIS filter miniports share the name of the physical adapter and show up through
    // NetworkInterface.GetAllNetworkInterfaces() on some systems. They are not real adapters.
    private static readonly string[] FilterInterfacePatterns =
    {
        "qos packet scheduler", "wfp ", "wfp-", "native wifi filter", "lightweight filter",
        "filter driver", "packet scheduler-0000", "scheduler-0000", "wfp 802.3", "wfp native mac",
    };

    public static bool IsFilterInterface(string name, string description)
    {
        var text = $"{name} {description}";
        return MatchesAny(text, FilterInterfacePatterns);
    }

    public static (AdapterKind Kind, bool IsVpn, bool IsVirtual) Classify(
        string name,
        string description,
        NetworkInterfaceType type,
        IReadOnlyList<string> vpnPatterns)
    {
        var text = $"{name} {description}";

        if (type == NetworkInterfaceType.Loopback)
        {
            return (AdapterKind.Loopback, false, true);
        }

        // A phone tether never counts as a VPN even if a generic pattern is present.
        if (MatchesAny(text, TetherPatterns))
        {
            return (AdapterKind.UsbTether, false, false);
        }

        // Known non-VPN virtual adapters (WAN Miniports, Teredo, 6to4, IP-HTTPS, debug adapters...)
        // must be checked before the VPN patterns, because "tunnel" would otherwise match them.
        if (MatchesAny(text, VirtualPatterns))
        {
            return (AdapterKind.Virtual, false, true);
        }

        if (MatchesAny(text, vpnPatterns))
        {
            return (AdapterKind.Vpn, true, true);
        }

        if (type == NetworkInterfaceType.Tunnel || type == NetworkInterfaceType.Ppp)
        {
            // PPP without a VPN-looking name is usually a RAS/VPN link.
            return (AdapterKind.Vpn, true, true);
        }

        return type switch
        {
            NetworkInterfaceType.Wireless80211 => (AdapterKind.WiFi, false, false),
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit
                => (AdapterKind.Ethernet, false, false),
            NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => (AdapterKind.Other, false, false),
            _ => (AdapterKind.Other, false, false),
        };
    }

    public static bool MatchesAny(string text, IReadOnlyList<string> patterns)
    {
        if (string.IsNullOrWhiteSpace(text) || patterns.Count == 0)
        {
            return false;
        }

        foreach (var pattern in patterns)
        {
            if (!string.IsNullOrWhiteSpace(pattern) && text.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string KindLabel(AdapterKind kind, bool isVpn = false) => kind switch
    {
        AdapterKind.WiFi => "Wi-Fi",
        AdapterKind.Ethernet => "Ethernet",
        AdapterKind.UsbTether => "USB-модем / телефон",
        AdapterKind.Vpn => "VPN",
        AdapterKind.Virtual => "Виртуальный",
        AdapterKind.Loopback => "Loopback",
        _ => isVpn ? "VPN" : "Сеть",
    };
}
