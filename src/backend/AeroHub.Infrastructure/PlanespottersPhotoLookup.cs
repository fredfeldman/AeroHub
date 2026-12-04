using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

/// <summary>
/// Free, key-less aircraft photo lookup backed by the public planespotters.net API
/// (https://www.planespotters.net/photo/api), attributed via <see cref="AircraftPhotoInfo"/>.
/// Results (including "no photo found") are cached and requests are throttled to stay
/// within planespotters' documented courtesy rate limit of roughly one request per second.
/// </summary>
public sealed class PlanespottersPhotoLookup(IHttpClientFactory httpClientFactory) : IAircraftPhotoLookup
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan MinimumRequestInterval = TimeSpan.FromMilliseconds(1100);

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _throttle = new(1, 1);
    private DateTimeOffset _lastRequestAtUtc = DateTimeOffset.MinValue;

    /// <summary>True for a six-character ICAO 24-bit address (hex digits only).</summary>
    public static bool IsIcaoHexAddress(string? value)
    {
        return value is { Length: 6 } && value.All(Uri.IsHexDigit);
    }

    public async Task<AircraftPhotoInfo?> GetPhotoAsync(string hexAddress, CancellationToken cancellationToken = default)
    {
        if (!IsIcaoHexAddress(hexAddress))
        {
            return null;
        }

        var hex = hexAddress.ToLowerInvariant();

        if (TryGetCached(hex, out var cachedPhoto))
        {
            return cachedPhoto;
        }

        await _throttle.WaitAsync(cancellationToken);

        try
        {
            // Another caller may have fetched this address while we waited for the throttle.
            if (TryGetCached(hex, out cachedPhoto))
            {
                return cachedPhoto;
            }

            var waitFor = MinimumRequestInterval - (DateTimeOffset.UtcNow - _lastRequestAtUtc);

            if (waitFor > TimeSpan.Zero)
            {
                await Task.Delay(waitFor, cancellationToken);
            }

            var (photo, isDefinitive) = await FetchAsync(hex, cancellationToken);
            _lastRequestAtUtc = DateTimeOffset.UtcNow;

            // Only cache real answers ("photo" or "no photo"); transient failures retry next time.
            if (isDefinitive)
            {
                _cache[hex] = new CacheEntry(photo, DateTimeOffset.UtcNow);
            }

            return photo;
        }
        finally
        {
            _throttle.Release();
        }
    }

    private bool TryGetCached(string hex, out AircraftPhotoInfo? photo)
    {
        if (_cache.TryGetValue(hex, out var cached) && DateTimeOffset.UtcNow - cached.CachedAtUtc < CacheLifetime)
        {
            photo = cached.Photo;
            return true;
        }

        photo = null;
        return false;
    }

    private async Task<(AircraftPhotoInfo? Photo, bool IsDefinitive)> FetchAsync(string hex, CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient("planespotters");
            var response = await client.GetFromJsonAsync<PlanespottersResponse>(
                $"https://api.planespotters.net/pub/photos/hex/{hex}",
                cancellationToken);

            var photo = response?.Photos?.FirstOrDefault();

            if (photo?.ThumbnailLarge?.Src is null && photo?.Thumbnail?.Src is null)
            {
                return (null, true);
            }

            return (new AircraftPhotoInfo(
                photo.Thumbnail?.Src ?? photo.ThumbnailLarge!.Src!,
                photo.ThumbnailLarge?.Src,
                photo.Photographer,
                photo.Link), true);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return (null, true);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return (null, false);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, false);
        }
    }

    private readonly record struct CacheEntry(AircraftPhotoInfo? Photo, DateTimeOffset CachedAtUtc);

    private sealed record PlanespottersResponse([property: JsonPropertyName("photos")] IReadOnlyList<PlanespottersPhoto>? Photos);

    private sealed record PlanespottersPhoto(
        [property: JsonPropertyName("thumbnail")] PlanespottersImage? Thumbnail,
        [property: JsonPropertyName("thumbnail_large")] PlanespottersImage? ThumbnailLarge,
        [property: JsonPropertyName("link")] string? Link,
        [property: JsonPropertyName("photographer")] string? Photographer);

    private sealed record PlanespottersImage([property: JsonPropertyName("src")] string? Src);
}
