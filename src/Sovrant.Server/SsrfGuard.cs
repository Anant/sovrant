using System.Net;
using System.Net.Sockets;
using Sovrant.Tools.Core;

namespace Sovrant.Server;

/// <summary>
/// Shared SSRF guard used by any route that accepts a user-supplied URL.
/// Blocks hosts that resolve to any address <see cref="OutboundAddressGuard"/> refuses
/// (loopback, private, link-local, CGNAT, IPv4-mapped forms and the like), and unresolvable hosts.
/// </summary>
internal static class SsrfGuard
{
    internal static async Task<bool> IsReservedAddressAsync(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
            return OutboundAddressGuard.IsBlocked(ip);

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
            return addresses.Any(OutboundAddressGuard.IsBlocked);
        }
        catch (SocketException)
        {
            // Unresolvable host — block to be safe.
            return true;
        }
    }
}
