using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Sovrant.Server;

/// <summary>
/// Where Server listens. This machine only unless <c>SOVRANT_BIND</c> says otherwise: <c>*</c> (or
/// <c>0.0.0.0</c>) for every network interface, or one IP address.
/// </summary>
internal static class ListenAddress
{
    public static void Listen(KestrelServerOptions options, string? bind, int port, Action<ListenOptions>? configure = null)
    {
        configure ??= _ => { };
        var value = bind?.Trim();
        if (string.IsNullOrEmpty(value) || value.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            if (port == 0)
                options.Listen(IPAddress.Loopback, port, configure); // "localhost" can't take "any free port"
            else
                options.ListenLocalhost(port, configure);
        }
        else if (value is "*" or "0.0.0.0" or "::")
        {
            options.ListenAnyIP(port, configure);
        }
        else if (IPAddress.TryParse(value, out var address))
        {
            options.Listen(address, port, configure);
        }
        else
        {
            throw new InvalidOperationException($"SOVRANT_BIND must be localhost, * or an IP address, not '{value}'.");
        }
    }
}
