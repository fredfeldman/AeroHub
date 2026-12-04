using System.Text.Json;
using AeroHub.Contracts;

namespace AeroHub.Infrastructure.ExternalDecoders;

/// <summary>What one line of decoder output turned into.</summary>
public enum DumpDecoderLineKind
{
    /// <summary>A frame that carried an ACARS message; <see cref="DumpDecoderLine.Record"/> is set.</summary>
    Message,

    /// <summary>A valid frame with nothing AeroHub turns into a message (squitters, link management).</summary>
    NoMessage,

    /// <summary>Not JSON, or JSON that isn't dumphfdl/dumpvdl2 output.</summary>
    Malformed,
}

public readonly record struct DumpDecoderLine(DumpDecoderLineKind Kind, ExternalDecoderRecord? Record, string? Version, string? Problem);

/// <summary>
/// Converts the JSON that dumphfdl and dumpvdl2 write with <c>--output decoded:json:...</c>
/// into the <see cref="ExternalDecoderRecord"/> the import mapper already understands.
/// Both decoders embed ACARS through libacars, as an <c>acars</c> object somewhere below the
/// frame (dumphfdl: <c>hfdl.lpdu.hfnpdu.acars</c>; dumpvdl2: <c>vdl2.avlc.acars</c>).
/// </summary>
public static class DumpDecoderJsonAdapter
{
    private const int MaximumSearchDepth = 8;

    public static DumpDecoderLine Convert(string line)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException exception)
        {
            return new DumpDecoderLine(DumpDecoderLineKind.Malformed, null, null, $"Output is not valid JSON: {exception.Message}");
        }

        using (document)
        {
            try
            {
                return ConvertDocument(document.RootElement);
            }
            catch (Exception exception) when (exception is InvalidOperationException or FormatException)
            {
                // A field of an unexpected JSON type that a check above missed: one bad frame,
                // not a reason to stop the decoder.
                return new DumpDecoderLine(DumpDecoderLineKind.Malformed, null, null, $"Output has a field of an unexpected type: {exception.Message}");
            }
        }
    }

    private static DumpDecoderLine ConvertDocument(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new DumpDecoderLine(DumpDecoderLineKind.Malformed, null, null, "Output line is not a JSON object.");
        }

        if (root.TryGetProperty("hfdl", out var hfdl) && hfdl.ValueKind == JsonValueKind.Object)
        {
            return ConvertFrame(hfdl, "dumphfdl", "HFDL", "application/json; decoder=dumphfdl", FindHfdlParties);
        }

        if (root.TryGetProperty("vdl2", out var vdl2) && vdl2.ValueKind == JsonValueKind.Object)
        {
            return ConvertFrame(vdl2, "dumpvdl2", "VDL2", "application/json; decoder=dumpvdl2", FindVdl2Parties);
        }

        return new DumpDecoderLine(DumpDecoderLineKind.Malformed, null, null, "Output line has neither an 'hfdl' nor a 'vdl2' frame.");
    }

    private delegate (string? Aircraft, string? Station, string? Direction) PartyFinder(JsonElement frame);

    private static DumpDecoderLine ConvertFrame(JsonElement frame, string app, string transport, string sourceFormat, PartyFinder findParties)
    {
        var version = frame.TryGetProperty("app", out var appInfo) ? GetString(appInfo, "ver") : null;

        if (FindObject(frame, "acars", 0) is not { } acars)
        {
            return new DumpDecoderLine(DumpDecoderLineKind.NoMessage, null, version, null);
        }

        var label = GetString(acars, "label");
        var text = GetString(acars, "msg_text") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(label))
        {
            return new DumpDecoderLine(DumpDecoderLineKind.NoMessage, null, version, null);
        }

        var (aircraft, station, direction) = findParties(frame);
        var registration = GetString(acars, "reg")?.TrimStart('.').Trim();
        var isValid = !GetBool(acars, "err") && GetBool(acars, "crc_ok", defaultValue: true) && !GetBool(frame, "err");

        var record = new ExternalDecoderRecord(
            Payload: $"{label} {text}".Trim(),
            Kind: AviationMessageKind.Acars,
            Transport: transport,
            SourceApp: app,
            SourceFormat: sourceFormat,
            SourceVersion: version,
            Station: GetString(frame, "station") ?? station,
            Direction: direction,
            IsValid: isValid,
            OriginalTimestampUtc: GetTimestamp(frame),
            FrequencyMHz: frame.TryGetProperty("freq", out var freq) && freq.ValueKind == JsonValueKind.Number && freq.TryGetDouble(out var hertz) ? hertz / 1_000_000 : null,
            AircraftIdentifier: string.IsNullOrEmpty(registration) ? aircraft : registration,
            MessageReference: GetString(acars, "msg_num"));

        return new DumpDecoderLine(DumpDecoderLineKind.Message, record, version, null);
    }

    private static (string?, string?, string?) FindHfdlParties(JsonElement frame)
    {
        if (!frame.TryGetProperty("lpdu", out var lpdu) || lpdu.ValueKind != JsonValueKind.Object)
        {
            return (null, null, null);
        }

        var source = lpdu.TryGetProperty("src", out var src) ? src : default;
        var destination = lpdu.TryGetProperty("dst", out var dst) ? dst : default;
        var fromAircraft = IsType(source, "Aircraft");
        var aircraftParty = fromAircraft ? source : destination;
        var groundParty = fromAircraft ? destination : source;
        var icao = aircraftParty.ValueKind == JsonValueKind.Object && aircraftParty.TryGetProperty("ac_info", out var info) ? GetString(info, "icao") : null;
        var station = groundParty.ValueKind == JsonValueKind.Object ? GetString(groundParty, "name") : null;

        return (icao, station, fromAircraft ? "air-to-ground" : "ground-to-air");
    }

    private static (string?, string?, string?) FindVdl2Parties(JsonElement frame)
    {
        if (!frame.TryGetProperty("avlc", out var avlc) || avlc.ValueKind != JsonValueKind.Object)
        {
            return (null, null, null);
        }

        var source = avlc.TryGetProperty("src", out var src) ? src : default;
        var destination = avlc.TryGetProperty("dst", out var dst) ? dst : default;
        var fromAircraft = IsType(source, "Aircraft");
        var aircraftParty = fromAircraft ? source : destination;
        var address = aircraftParty.ValueKind == JsonValueKind.Object ? GetString(aircraftParty, "addr") : null;

        return (address, null, fromAircraft ? "air-to-ground" : "ground-to-air");
    }

    private static bool IsType(JsonElement party, string type)
    {
        return party.ValueKind == JsonValueKind.Object && string.Equals(GetString(party, "type"), type, StringComparison.OrdinalIgnoreCase);
    }

    private static JsonElement? FindObject(JsonElement element, string name, int depth)
    {
        if (element.ValueKind != JsonValueKind.Object || depth > MaximumSearchDepth)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (property.NameEquals(name))
            {
                return property.Value;
            }

            if (FindObject(property.Value, name, depth + 1) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static DateTimeOffset? GetTimestamp(JsonElement frame)
    {
        if (!frame.TryGetProperty("t", out var time) || time.ValueKind != JsonValueKind.Object
            || !time.TryGetProperty("sec", out var seconds) || seconds.ValueKind != JsonValueKind.Number || !seconds.TryGetInt64(out var unixSeconds))
        {
            return null;
        }

        var microseconds = time.TryGetProperty("usec", out var usec) && usec.ValueKind == JsonValueKind.Number && usec.TryGetInt64(out var value) ? value : 0;

        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).AddTicks(microseconds * 10);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool GetBool(JsonElement element, string name, bool defaultValue = false)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return defaultValue;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => defaultValue,
        };
    }
}
