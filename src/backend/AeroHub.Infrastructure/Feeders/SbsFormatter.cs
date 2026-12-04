using System.Globalization;
using System.Text.RegularExpressions;
using AeroHub.Contracts;
using AeroHub.Infrastructure.Alerts;

namespace AeroHub.Infrastructure.Feeders;

/// <summary>
/// Formats aircraft tracks as BaseStation (SBS-1) lines, the CSV that dump1090 serves on port
/// 30003. A track becomes up to four lines, as a receiver would send them: MSG,1
/// (identification), MSG,3 (airborne position), MSG,4 (velocity) and MSG,6 (squawk, with the
/// emergency flag set for 7500/7600/7700 or an ADS-B emergency status). Every line has the 22
/// standard fields and ends in CRLF. Numbers and dates use the invariant culture, so a
/// machine set to a comma-decimal locale still writes valid CSV.
/// </summary>
public static partial class SbsFormatter
{
    private const int FieldCount = 22;

    /// <summary>
    /// Lines for one track update, or none when the track isn't an ICAO-addressed aircraft
    /// (Remote ID drones and sondes have no 24-bit address to report). With statusOnly (only
    /// the squawk changed, the position is the one already sent) just the MSG,6 line, stamped
    /// with the time it was heard rather than the old position time.
    /// </summary>
    public static IReadOnlyList<string> FormatTrack(AircraftTrackSnapshot track, DateTimeOffset loggedAtUtc, bool statusOnly = false)
    {
        var hex = track.AircraftIdentifier.Trim().ToUpperInvariant();

        if (!IcaoAddress().IsMatch(hex))
        {
            return [];
        }

        var lines = new List<string>(4);
        var generatedAtUtc = track.UpdatedAtUtc.ToUniversalTime();
        loggedAtUtc = loggedAtUtc.ToUniversalTime();
        var isEmergency = AircraftAlertRules.Classify(track.Squawk, track.Emergency) is not null;

        if (statusOnly)
        {
            if (AircraftAlertRules.NormalizeSquawk(track.Squawk) is { } statusSquawk)
            {
                var fields = NewLine(6, hex, loggedAtUtc, loggedAtUtc);
                fields[17] = statusSquawk;
                SetFlags(fields, isEmergency);
                lines.Add(Join(fields));
            }

            return lines;
        }

        if (!string.IsNullOrWhiteSpace(track.Callsign))
        {
            var fields = NewLine(1, hex, generatedAtUtc, loggedAtUtc);
            fields[10] = Sanitize(track.Callsign.Trim());
            lines.Add(Join(fields));
        }

        if (track.Latitude is { } latitude && track.Longitude is { } longitude)
        {
            var fields = NewLine(3, hex, generatedAtUtc, loggedAtUtc);
            fields[11] = Number(track.AltitudeFeet, "0");
            fields[14] = Number(latitude, "0.00000");
            fields[15] = Number(longitude, "0.00000");
            SetFlags(fields, isEmergency);
            lines.Add(Join(fields));
        }

        if (track.GroundSpeedKnots is not null || track.TrackDegrees is not null)
        {
            var fields = NewLine(4, hex, generatedAtUtc, loggedAtUtc);
            fields[12] = Number(track.GroundSpeedKnots, "0.#");
            fields[13] = Number(track.TrackDegrees, "0.#");
            SetFlags(fields, isEmergency);
            lines.Add(Join(fields));
        }

        if (AircraftAlertRules.NormalizeSquawk(track.Squawk) is { } squawk)
        {
            var fields = NewLine(6, hex, generatedAtUtc, loggedAtUtc);
            fields[17] = squawk;
            SetFlags(fields, isEmergency);
            lines.Add(Join(fields));
        }

        return lines;
    }

    private static string[] NewLine(int messageType, string hex, DateTimeOffset generatedAtUtc, DateTimeOffset loggedAtUtc)
    {
        var fields = new string[FieldCount];
        Array.Fill(fields, string.Empty);
        fields[0] = "MSG";
        fields[1] = messageType.ToString(CultureInfo.InvariantCulture);
        fields[2] = "1";
        fields[3] = "1";
        fields[4] = hex;
        fields[5] = "1";
        fields[6] = generatedAtUtc.ToString("yyyy'/'MM'/'dd", CultureInfo.InvariantCulture);
        fields[7] = generatedAtUtc.ToString("HH':'mm':'ss'.'fff", CultureInfo.InvariantCulture);
        fields[8] = loggedAtUtc.ToString("yyyy'/'MM'/'dd", CultureInfo.InvariantCulture);
        fields[9] = loggedAtUtc.ToString("HH':'mm':'ss'.'fff", CultureInfo.InvariantCulture);
        return fields;
    }

    /// <summary>
    /// Alert (squawk changed), emergency, SPI and on-ground flags. BaseStation writes true as
    /// -1. AeroHub's tracks only carry the emergency state, so the others stay 0.
    /// </summary>
    private static void SetFlags(string[] fields, bool isEmergency)
    {
        fields[18] = "0";
        fields[19] = isEmergency ? "-1" : "0";
        fields[20] = "0";
        fields[21] = "0";
    }

    private static string Number(double? value, string format)
    {
        return value is { } number && double.IsFinite(number) ? number.ToString(format, CultureInfo.InvariantCulture) : string.Empty;
    }

    /// <summary>Callsigns come from feeds; keep the CSV intact whatever they contain.</summary>
    private static string Sanitize(string callsign)
    {
        var cleaned = new string(callsign.Where(character => character != ',' && !char.IsControl(character)).ToArray());
        return cleaned.Length <= 8 ? cleaned : cleaned[..8];
    }

    private static string Join(string[] fields) => string.Join(',', fields) + "\r\n";

    [GeneratedRegex("^[0-9A-F]{6}$")]
    private static partial Regex IcaoAddress();
}
