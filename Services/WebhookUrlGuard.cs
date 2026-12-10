#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using System.Net.Sockets;

namespace DotnetOutboxPattern.Services;

/// <summary>
/// Blocks outbound webhook requests to non-public targets (server-side request forgery protection)
/// </summary>
public static class WebhookUrlGuard
{
    /// <summary>
    /// Checks whether a webhook URL may be requested: scheme must be http or https, and every address
    /// the host resolves to must be public
    /// </summary>
    /// <param name="uri">The absolute URL to check.</param>
    /// <param name="cancellationToken">Cancels the DNS lookup.</param>
    /// <returns>
    /// True when the URL is allowed. False when the scheme is not http/https, the host is empty,
    /// the host cannot be resolved, or any resolved address is loopback, link-local, private or unspecified.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled during DNS lookup.</exception>
    public static async Task<bool> IsAllowedAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri)
            return false;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        // Uri.Host keeps brackets around IPv6 literals (e.g. "[::1]"), which IPAddress.TryParse rejects.
        var host = uri.Host.Trim('[', ']');
        if (host.Length == 0)
            return false;

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
            }
            catch (SocketException)
            {
                return false;
            }
        }

        return addresses.Length > 0 && addresses.All(IsAddressAllowed);
    }

    /// <summary>
    /// Determines whether an IP address is public, i.e. not loopback, link-local, private or unspecified
    /// </summary>
    /// <param name="address">The address to check. IPv4-mapped IPv6 addresses are evaluated as their IPv4 form.</param>
    /// <returns>True when the address is public; false otherwise.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="address"/> is null.</exception>
    public static bool IsAddressAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return false;

        var bytes = address.GetAddressBytes();

        // Unspecified: 0.0.0.0 or ::
        if (bytes.All(b => b == 0))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Link-local fe80::/10 and unique local fc00::/7
            return !address.IsIPv6LinkLocal && (bytes[0] & 0xFE) != 0xFC;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254));
        }

        return false;
    }
}
