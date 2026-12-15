namespace Lolitacoding.Aspire.RocketMQ;

/// <summary>
/// The parsed form of a RocketMQ connection string (<c>NameServer=host:port[;Proxy=host:port]</c>).
/// </summary>
/// <param name="NameServer">The NameServer address, or <see langword="null"/> when the segment is absent.</param>
/// <param name="Proxy">The Proxy address, or <see langword="null"/> when the segment is absent.</param>
internal readonly record struct RocketMQConnectionStringInfo(string? NameServer, string? Proxy);

/// <summary>
/// Parses the connection string that the RocketMQ hosting integration produces.
/// </summary>
internal static class RocketMQConnectionString
{
    /// <summary>
    /// The connection string segment that carries the host-visible NameServer address.
    /// </summary>
    internal const string NameServerSegment = "NameServer";

    /// <summary>
    /// The connection string segment that carries the gRPC Proxy address.
    /// </summary>
    internal const string ProxySegment = "Proxy";

    /// <summary>
    /// Parses <paramref name="connectionString"/>.
    /// </summary>
    /// <param name="connectionString">The connection string to parse.</param>
    /// <returns>The parsed segments.</returns>
    /// <exception cref="InvalidOperationException">The connection string is malformed or contains an unknown key.</exception>
    internal static RocketMQConnectionStringInfo Parse(string connectionString)
    {
        string? nameServer = null;
        string? proxy = null;

        foreach (var segment in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = segment.IndexOf('=');

            if (separator <= 0)
            {
                throw new InvalidOperationException(
                    $"The RocketMQ connection string segment '{segment}' is not a key=value pair.");
            }

            var key = segment[..separator].Trim();
            var value = segment[(separator + 1)..].Trim();

            if (key.Equals(NameServerSegment, StringComparison.OrdinalIgnoreCase))
            {
                nameServer = value;
            }
            else if (key.Equals(ProxySegment, StringComparison.OrdinalIgnoreCase))
            {
                proxy = value;
            }
            else
            {
                throw new InvalidOperationException(
                    $"The RocketMQ connection string key '{key}' is not supported. Supported keys are " +
                    $"'{NameServerSegment}' and '{ProxySegment}'.");
            }
        }

        return new RocketMQConnectionStringInfo(nameServer, proxy);
    }
}
