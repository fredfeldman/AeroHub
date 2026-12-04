namespace AeroHub.Contracts;

/// <summary>
/// An aircraft that is squawking an emergency code (7500, 7600, 7700) or reporting an ADS-B
/// emergency status. An alert stays active while the aircraft keeps reporting it and is
/// cleared when the aircraft reports something else or is no longer heard.
/// </summary>
public sealed record AircraftAlert(
    string Id,
    string AircraftIdentifier,
    // "unlawful-interference", "radio-failure", "emergency", "minimum-fuel", "medical", "downed" or "reserved".
    string Kind,
    // "Critical" or "Warning".
    string Severity,
    string Description,
    string? Squawk,
    string? Emergency,
    string? Callsign,
    string? Registration,
    double? Latitude,
    double? Longitude,
    double? AltitudeFeet,
    DateTimeOffset RaisedAtUtc,
    DateTimeOffset LastSeenAtUtc,
    DateTimeOffset? ClearedAtUtc = null,
    // Why it ended: "reported-normal" or "not-heard".
    string? ClearedReason = null)
{
    public bool IsActive => ClearedAtUtc is null;
}
