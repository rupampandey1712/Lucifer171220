using System.Net;
using System.Net.Sockets;

namespace StaySphere.Application.Catalog;

/// <summary>
/// Which URLs StaySphere will fetch on a host's behalf (calendar feeds): HTTPS on the default port, a real host name
/// and, once resolved, only public internet addresses. Blocks the private network, loopback, link-local (cloud metadata
/// at 169.254.169.254), carrier-grade NAT, multicast and reserved ranges, in IPv4 and IPv6 (including IPv4-mapped).
/// </summary>
public static class OutboundUrlPolicy
{
    public const int MaxUrlLength = 2000;

    public static (Uri? Url, string? Error) Validate(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > MaxUrlLength) return (null, "Paste the calendar's iCal address (it usually ends in .ics).");
        input = input.Trim();
        if (input.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) input = "https://" + input["webcal://".Length..];
        if (!Uri.TryCreate(input, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            return (null, "The calendar address must start with https://.");
        if (!url.IsDefaultPort) return (null, "The calendar address can't use a custom port.");
        if (!string.IsNullOrEmpty(url.UserInfo)) return (null, "The calendar address can't include a username or password.");
        if (url.HostNameType != UriHostNameType.Dns || !url.Host.Contains('.') || url.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || url.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) || url.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return (null, "Use the calendar's public web address, not an IP address or a local network name.");
        return (url, null);
    }

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224                      // this network, private, loopback, multicast/reserved
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)                                    // carrier-grade NAT
                || (b[0] == 169 && b[1] == 254)                                                  // link-local (cloud metadata)
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)    // private
                || (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2))                        // IETF, TEST-NET-1
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19)) || (b[0] == 198 && b[1] == 51 && b[2] == 100) // benchmarking, TEST-NET-2
                || (b[0] == 203 && b[1] == 0 && b[2] == 113));                                   // TEST-NET-3
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6None)) return false;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return false;                    // unique local fc00::/7
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false; // documentation 2001:db8::/32
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B) return false; // NAT64 (could reach IPv4 private)
            return (b[0] & 0xE0) == 0x20;                               // only global unicast 2000::/3
        }
        return false;
    }
}
