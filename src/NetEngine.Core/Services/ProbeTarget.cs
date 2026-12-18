using System.Net;

namespace NetEngine.Core.Services;

/// <summary>A host/port pair used to check whether an adapter really reaches the internet.</summary>
public readonly record struct ProbeTarget(string Host, int Port, IPAddress? Address)
{
    public static bool TryParse(string text, out ProbeTarget target)
    {
        target = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        text = text.Trim();
        string host;
        string portText;
        if (text.StartsWith('['))
        {
            var end = text.IndexOf(']');
            if (end < 0)
            {
                return false;
            }

            host = text[1..end];
            portText = end + 1 < text.Length && text[end + 1] == ':' ? text[(end + 2)..] : "443";
        }
        else
        {
            var colon = text.LastIndexOf(':');
            if (colon > 0 && text.IndexOf(':') == colon)
            {
                host = text[..colon];
                portText = text[(colon + 1)..];
            }
            else
            {
                host = text;
                portText = "443";
            }
        }

        if (string.IsNullOrWhiteSpace(host) || !int.TryParse(portText, out var port) || port is < 1 or > 65535)
        {
            return false;
        }

        IPAddress? address = IPAddress.TryParse(host, out var parsed) ? parsed : null;
        target = new ProbeTarget(host, port, address);
        return true;
    }
}
