using System.Globalization;

namespace Lolitacoding.Aspire.RocketMQ;

/// <summary>
/// Helpers for the <c>host:port</c> addresses that appear in RocketMQ connection strings.
/// </summary>
internal static class RocketMQEndpoint
{
    /// <summary>
    /// Splits a <c>host:port</c> address. An optional <c>http://</c> or <c>https://</c> prefix is removed, because
    /// <c>RocketMQ.Client</c> accepts both forms.
    /// </summary>
    /// <param name="value">The address to split.</param>
    /// <param name="name">The name of the connection the address came from, used in error messages.</param>
    /// <returns>The host and the port.</returns>
    /// <exception cref="InvalidOperationException">The address is not a <c>host:port</c> pair.</exception>
    internal static (string Host, int Port) SplitHostAndPort(string value, string name)
    {
        var address = value;

        if (address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            address = address[(address.IndexOf("://", StringComparison.Ordinal) + 3)..].TrimEnd('/');
        }

        var separator = address.LastIndexOf(':');

        if (separator <= 0 ||
            !int.TryParse(address[(separator + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
        {
            throw new InvalidOperationException(
                $"The RocketMQ address '{value}' of '{name}' is not a host:port pair.");
        }

        var host = address[..separator];

        // Endpoint references render IPv6 addresses as [::1], which TcpClient does not accept.
        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
        }

        return (host, port);
    }
}
