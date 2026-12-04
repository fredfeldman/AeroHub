using System.Text.Json;
using System.Text.Json.Serialization;

namespace AeroHub.Contracts;

/// <summary>
/// One aircraft line from a readsb/dump1090-style NDJSON import. Accepts both the
/// camelCase names used by AeroHub's own samples (<c>altBaro</c>, <c>seenPos</c>,
/// <c>aircraftType</c>, <c>registration</c>) and readsb's native names (<c>alt_baro</c>,
/// <c>seen_pos</c>, <c>t</c>, <c>r</c>). Barometric altitude may be a number or the
/// string <c>"ground"</c>, so it is kept as raw JSON and read through <see cref="AltitudeFeet"/>.
/// </summary>
public sealed record AdsbAircraftImportRecord(
    string? Hex,
    string? Flight,
    double? Lat,
    double? Lon,
    JsonElement? AltBaro,
    double? Gs,
    double? Track,
    double? SeenPos,
    int? Messages,
    double? Rssi,
    string? SourceApp,
    string? SourceFormat,
    string? SourceVersion,
    DateTimeOffset? OriginalTimestampUtc,
    string? Category = null,
    string? AircraftType = null,
    string? Registration = null,
    [property: JsonPropertyName("alt_baro")] JsonElement? AltBaroReadsb = null,
    [property: JsonPropertyName("seen_pos")] double? SeenPosReadsb = null,
    [property: JsonPropertyName("t")] string? AircraftTypeReadsb = null,
    [property: JsonPropertyName("r")] string? RegistrationReadsb = null,
    string? Squawk = null,
    string? Emergency = null)
{
    /// <summary>Barometric altitude in feet; null when absent or reported as "ground".</summary>
    [JsonIgnore]
    public double? AltitudeFeet => ReadNumber(AltBaro) ?? ReadNumber(AltBaroReadsb);

    [JsonIgnore]
    public double? SeenPositionSeconds => SeenPos ?? SeenPosReadsb;

    [JsonIgnore]
    public string? EffectiveAircraftType => string.IsNullOrWhiteSpace(AircraftType) ? AircraftTypeReadsb : AircraftType;

    [JsonIgnore]
    public string? EffectiveRegistration => string.IsNullOrWhiteSpace(Registration) ? RegistrationReadsb : Registration;

    private static double? ReadNumber(JsonElement? element)
    {
        return element is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) ? number : null;
    }
}
