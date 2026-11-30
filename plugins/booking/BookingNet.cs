using System.Net;
using System.Net.Sockets;

namespace MatCMS.Plugin.Booking;

/// <summary>
/// The one wall every outgoing call of the plugin goes through — the portals' calendars, the central site of a federation, Rentlio. Only https, no
/// user/password in the address, and every connection (the first and each redirect) only to a PUBLIC address, checked on the resolved IP INSIDE the
/// connect itself: a host name that resolves to 127.0.0.1, 10.x, 169.254.x … or an IPv6 private range is refused, also when it changes between two
/// lookups. A new outgoing call takes <see cref="Handler"/>, never a plain <see cref="HttpClient"/>.
/// </summary>
public static class BookingNet
{
    /// <summary>A handler that connects only to public addresses. No automatic redirects: a caller that follows one checks the new address with <see cref="Check"/>.</summary>
    public static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        ConnectCallback = async (context, token) =>
        {
            var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
            var allowed = addresses.Where(IsPublic).ToList();
            if (allowed.Count == 0) throw new HttpRequestException(BookingStrings.Pack("booking.net.notPublic"));
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(allowed[0], context.DnsEndPoint.Port, token); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        }
    };

    /// <summary>The address as given: absolute, https, no user/password in it, not an inner host by name or number. Throws with a reason a host understands.</summary>
    public static Uri Check(string url)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u)) throw new HttpRequestException(BookingStrings.Pack("booking.net.incomplete"));
        if (u.Scheme != Uri.UriSchemeHttps) throw new HttpRequestException(BookingStrings.Pack("booking.net.httpsOnly"));
        if (u.UserInfo.Length > 0) throw new HttpRequestException(BookingStrings.Pack("booking.net.userInfo"));
        if (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && !IsPublic(ip)) throw new HttpRequestException(BookingStrings.Pack("booking.net.notPublic"));
        if (u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException(BookingStrings.Pack("booking.net.notPublic"));
        return u;
    }

    /// <summary>Only addresses of the public internet: no loopback, private, link-local, carrier-grade NAT, benchmark, multicast or reserved ranges.</summary>
    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224 || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 192 && b[1] == 0 && b[2] == 0)
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19)));
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (b[0] & 0xFE) == 0xFC || ip.Equals(IPAddress.IPv6Loopback)) return false;
            // an IPv4 address carried inside IPv6 is judged as that IPv4 address — a server that routes NAT64 (64:ff9b::/96) or 6to4 (2002::/16) reaches it
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b.Skip(4).Take(8).All(x => x == 0)) return IsPublic(new IPAddress(b[12..16]));
            if (b[0] == 0x20 && b[1] == 0x02) return IsPublic(new IPAddress(b[2..6]));
            // translators that hide the IPv4 address another way are refused outright: the local-use NAT64 prefix 64:ff9b:1::/48 (what IPv6-only Docker
            // or Kubernetes hosts configure), Teredo 2001::/32, SIIT ::ffff:0:a.b.c.d and the old IPv4-compatible ::a.b.c.d
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4] == 0x00 && b[5] == 0x01) return false;
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false;
            if (b.Take(8).All(x => x == 0) && ((b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0) || (b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0))) return false;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The body of an answer, at most <paramref name="max"/> bytes — counted while reading, so an answer without a length (chunked) cannot fill the memory
    /// before it is found too big. Too big throws <see cref="HttpRequestException"/> with <paramref name="tooBigKey"/> (a key of <see cref="BookingStrings"/>).
    /// </summary>
    public static async Task<byte[]> ReadAsync(HttpResponseMessage res, int max, string tooBigKey, CancellationToken ct)
    {
        if (res.Content.Headers.ContentLength > max) throw new HttpRequestException(BookingStrings.Pack(tooBigKey));
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int n;
        while ((n = await stream.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + n > max) throw new HttpRequestException(BookingStrings.Pack(tooBigKey));
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }
}
