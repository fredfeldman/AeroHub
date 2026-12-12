using System.Net;
using System.Net.Sockets;

namespace AeroHub.Infrastructure;

public static class DroneAwareLanHttpHandlerFactory
{
    /// <summary>
    /// A handler that only connects to private LAN addresses, and also to this computer's
    /// loopback address when <paramref name="allowLoopback"/> is set (a feed served by another
    /// program on the same PC, such as StratoTrace).
    /// </summary>
    public static SocketsHttpHandler Create(
        Func<string, CancellationToken, Task<IPAddress[]>>? resolveAddresses = null,
        Func<EndPoint, CancellationToken, ValueTask<Stream>>? connectSocket = null,
        bool allowLoopback = false)
    {
        return new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = (context, cancellationToken) => ConnectToPrivateLanAddressAsync(
                context,
                cancellationToken,
                resolveAddresses ?? (async (host, token) => await Dns.GetHostAddressesAsync(host, token)),
                connectSocket,
                allowLoopback)
        };
    }

    public static bool IsPermittedAddress(IPAddress address, bool allowLoopback)
    {
        return IsPermittedAddress(address) || (allowLoopback && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address));
    }

    public static bool IsPermittedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168);
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6
            && (bytes[0] & 0xfe) == 0xfc;
    }

    private static async ValueTask<Stream> ConnectToPrivateLanAddressAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IPAddress[]>> resolveAddresses,
        Func<EndPoint, CancellationToken, ValueTask<Stream>>? connectSocket,
        bool allowLoopback)
    {
        var addresses = await resolveAddresses(context.DnsEndPoint.Host, cancellationToken);
        Exception? lastError = null;

        foreach (var address in addresses.Where(address => IsPermittedAddress(address, allowLoopback)))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                var endpoint = new IPEndPoint(address, context.DnsEndPoint.Port);
                if (connectSocket is not null)
                {
                    socket.Dispose();
                    return await connectSocket(endpoint, cancellationToken);
                }

                await socket.ConnectAsync(endpoint, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                if (exception is OperationCanceledException)
                {
                    throw;
                }

                lastError = exception;
            }
        }

        throw new HttpRequestException(
            allowLoopback
                ? $"Feed host '{context.DnsEndPoint.Host}' did not resolve to a reachable address on this computer or the private LAN."
                : $"DroneAware feed host '{context.DnsEndPoint.Host}' did not resolve to a reachable private LAN address.",
            lastError);
    }
}