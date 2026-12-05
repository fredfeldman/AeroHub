using System.Net;
using System.Net.Sockets;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

public sealed class DroneAwareLanHttpHandlerFactoryTests
{
    [Fact]
    public async Task ConnectCallback_rejects_public_dns_answers_before_socket_creation_and_resolves_again()
    {
        var resolutionCount = 0;
        var connectionCount = 0;
        using var handler = DroneAwareLanHttpHandlerFactory.Create(
            resolveAddresses: (_, _) =>
            {
                Interlocked.Increment(ref resolutionCount);
                return Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") });
            },
            connectSocket: (_, _) =>
            {
                Interlocked.Increment(ref connectionCount);
                return ValueTask.FromResult<Stream>(new MemoryStream());
            });
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://receiver.example:5000/api/detections"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://receiver.example:5000/api/detections"));

        Assert.Equal(2, resolutionCount);
        Assert.Equal(0, connectionCount);
    }

    [Fact]
    public void AddressPolicy_allows_private_ipv4_and_ipv6_ula_only()
    {
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("10.1.2.3")));
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("172.20.1.4")));
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("192.168.1.5")));
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("fd12::1")));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Loopback));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("169.254.169.254")));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("8.8.8.8")));
    }
}