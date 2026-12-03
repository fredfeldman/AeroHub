using System.Net;
using System.Text.Json;
using AeroHub.Api.Security;
using AeroHub.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AeroHub.Api.Tests;

public class ApiSecurityTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData("http://localhost:5173")]
    [InlineData("http://localhost:5157")]
    [InlineData("http://127.0.0.1:5173")]
    [InlineData("http://[::1]:5173")]
    [InlineData("http://localhost")]
    public void Local_origins_are_allowed(string origin)
    {
        Assert.True(LocalOriginPolicy.IsAllowedOrigin(origin));
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost.evil.example")]
    [InlineData("http://localhost:5173.evil.example")]
    [InlineData("http://192.168.1.20:5173")]
    [InlineData("null")]
    [InlineData("file://")]
    [InlineData("")]
    public void Remote_or_opaque_origins_are_rejected(string origin)
    {
        Assert.False(LocalOriginPolicy.IsAllowedOrigin(origin));
    }

    [Fact]
    public async Task Cross_site_post_is_rejected_before_reaching_the_endpoint()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/storage/retention/apply?messageDays=1&trackDays=1&diagnosticDays=1");
        request.Headers.Add("Origin", "https://evil.example");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Cross_site_hub_negotiation_is_rejected()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/hubs/aerohub?id=x");
        request.Headers.Add("Origin", "https://evil.example");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Local_origin_post_is_allowed()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/wefax/controls?isInverted=false&slantCorrection=0");
        request.Headers.Add("Origin", "http://localhost:5173");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Non_local_host_header_is_rejected()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Host = "rebind.evil.example";

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_api_route_returns_404_not_the_spa()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Photo_lookup_rejects_non_icao_identifiers_without_calling_out()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/aircraft/RID%3A1581F5FKD/photo");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Null_properties_are_omitted_from_json()
    {
        using var client = factory.CreateClient();

        var json = await client.GetStringAsync("/api/imports/dump1090/status");
        using var document = JsonDocument.Parse(json);

        Assert.All(document.RootElement.EnumerateObject(), property => Assert.NotEqual(JsonValueKind.Null, property.Value.ValueKind));
    }

    [Theory]
    [InlineData("A1B2C3", true)]
    [InlineData("a1b2c3", true)]
    [InlineData("RID:1581F5FKD", false)]
    [InlineData("A1B2CZ", false)]
    [InlineData("A1B2C", false)]
    public void Icao_hex_check(string value, bool expected)
    {
        Assert.Equal(expected, PlanespottersPhotoLookup.IsIcaoHexAddress(value));
    }
}
