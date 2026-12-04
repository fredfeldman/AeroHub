using System.Text.RegularExpressions;

namespace AeroHub.Infrastructure.Alerts;

/// <summary>What an aircraft's squawk and emergency status say, as an alert to raise.</summary>
public sealed record AlertCondition(string Kind, string Severity, string Description);

/// <summary>
/// Turns a squawk and an ADS-B emergency status into an alert condition. The emergency
/// status (from the aircraft's own ADS-B emergency message) wins over the squawk, because it
/// is more specific: "lifeguard" or "minfuel" have no squawk of their own.
/// </summary>
public static partial class AircraftAlertRules
{
    private static readonly Dictionary<string, AlertCondition> Squawks = new(StringComparer.Ordinal)
    {
        ["7500"] = new("unlawful-interference", "Critical", "Squawk 7500: unlawful interference (hijack)"),
        ["7600"] = new("radio-failure", "Warning", "Squawk 7600: radio failure"),
        ["7700"] = new("emergency", "Critical", "Squawk 7700: general emergency"),
    };

    // readsb/dump1090-fa "emergency" values (ADS-B emergency/priority status).
    private static readonly Dictionary<string, AlertCondition> EmergencyStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["general"] = new("emergency", "Critical", "ADS-B emergency: general emergency"),
        ["lifeguard"] = new("medical", "Warning", "ADS-B emergency: lifeguard / medical"),
        ["minfuel"] = new("minimum-fuel", "Warning", "ADS-B emergency: minimum fuel"),
        ["nordo"] = new("radio-failure", "Warning", "ADS-B emergency: no communications"),
        ["unlawful"] = new("unlawful-interference", "Critical", "ADS-B emergency: unlawful interference"),
        ["downed"] = new("downed", "Critical", "ADS-B emergency: downed aircraft"),
        ["reserved"] = new("reserved", "Warning", "ADS-B emergency: reserved status"),
    };

    /// <summary>The condition to alert on, or null when nothing reported is an emergency.</summary>
    public static AlertCondition? Classify(string? squawk, string? emergency)
    {
        if (emergency is not null && EmergencyStatuses.TryGetValue(emergency, out var fromStatus))
        {
            return fromStatus;
        }

        return squawk is not null && Squawks.TryGetValue(squawk, out var fromSquawk) ? fromSquawk : null;
    }

    /// <summary>
    /// True when the source reported the aircraft's status at all, so an absent condition
    /// means "normal" rather than "unknown". An ACARS position for the same aircraft carries
    /// neither field and must not clear an alert.
    /// </summary>
    public static bool ReportsStatus(string? squawk, string? emergency) => squawk is not null || emergency is not null;

    /// <summary>A Mode A code is four octal digits; anything else from a feed is dropped.</summary>
    public static string? NormalizeSquawk(string? squawk)
    {
        var trimmed = squawk?.Trim();
        return trimmed is not null && SquawkPattern().IsMatch(trimmed) ? trimmed : null;
    }

    /// <summary>A short lowercase status word, or null for anything that isn't one.</summary>
    public static string? NormalizeEmergency(string? emergency)
    {
        var trimmed = emergency?.Trim().ToLowerInvariant();
        return trimmed is { Length: > 0 and <= 16 } && trimmed.All(char.IsAsciiLetterLower) ? trimmed : null;
    }

    [GeneratedRegex("^[0-7]{4}$")]
    private static partial Regex SquawkPattern();
}
