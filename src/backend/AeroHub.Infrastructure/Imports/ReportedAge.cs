namespace AeroHub.Infrastructure.Imports;

/// <summary>
/// Turns a decoder's "seconds since heard" value into a time span that can't throw. A negative
/// age would date the report in the future, so it counts as "just now"; anything past a day
/// (including values too large for a <see cref="TimeSpan"/>) is capped at a day, which every
/// caller already treats as stale.
/// </summary>
public static class ReportedAge
{
    public static readonly TimeSpan Maximum = TimeSpan.FromDays(1);

    public static TimeSpan FromSeconds(double? seconds) => seconds switch
    {
        null => TimeSpan.Zero,
        double value when double.IsNaN(value) || value <= 0 => TimeSpan.Zero,
        double value when value >= Maximum.TotalSeconds => Maximum,
        double value => TimeSpan.FromSeconds(value),
    };

    /// <summary>A Unix time in seconds, or null when it is not a usable date.</summary>
    public static DateTimeOffset? FromUnixSeconds(double? seconds)
    {
        const double latest = 253402300799; // 9999-12-31T23:59:59Z

        return seconds is { } value && double.IsFinite(value) && value is >= 0 and <= latest
            ? DateTimeOffset.UnixEpoch.AddSeconds(value)
            : null;
    }
}
