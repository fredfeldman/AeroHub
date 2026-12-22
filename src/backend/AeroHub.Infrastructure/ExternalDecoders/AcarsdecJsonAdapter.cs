using System.Globalization;
using System.Text.Json;
using AeroHub.Contracts;

namespace AeroHub.Infrastructure.ExternalDecoders;

/// <summary>
/// Converts the JSON that acarsdec writes for each VHF ACARS message into the
/// <see cref="ExternalDecoderRecord"/> the import mapper already understands. acarsdec 4.x
/// writes it with <c>--output json:file:path=-</c> and 3.x with <c>-o 4</c>; both write one
/// flat object per line, e.g.
/// <c>{"timestamp":1752154097.84,"station_id":"KDFW","channel":2,"freq":131.825,"level":-34.6,
/// "error":0,"mode":"2","label":"H1","block_id":"9","ack":false,"tail":"N827NW","flight":"DL0123",
/// "msgno":"D01A","text":"...","end":true,"app":{"name":"acarsdec","ver":"4.1"}}</c>.
/// acarsdec prints only messages whose CRC passed, so every message is valid.
/// </summary>
public static class AcarsdecJsonAdapter
{
    public const string SourceApp = "acarsdec";
    public const string Transport = "VHF ACARS";
    public const string SourceFormat = "application/json; decoder=acarsdec";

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
            return Convert(document.RootElement);
        }
    }

    public static DumpDecoderLine Convert(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new DumpDecoderLine(DumpDecoderLineKind.Malformed, null, null, "Output line is not a JSON object.");
        }

        var version = root.TryGetProperty("app", out var app) && app.ValueKind == JsonValueKind.Object ? GetString(app, "ver") : null;
        var label = GetString(root, "label");

        if (string.IsNullOrWhiteSpace(label))
        {
            // Route output (--output routejson / -o 5) names a flight's airports but carries no
            // message; anything else without a label isn't acarsdec output.
            return GetString(root, "depa") is not null || GetString(root, "dsta") is not null
                ? new DumpDecoderLine(DumpDecoderLineKind.NoMessage, null, version, null)
                : new DumpDecoderLine(DumpDecoderLineKind.Malformed, null, version, "Output line has no ACARS label, so it isn't acarsdec message output.");
        }

        var text = GetString(root, "text") ?? string.Empty;

        // "_" followed by DEL is the _DEL label (a general response); spell it out rather
        // than store a control character.
        label = label.Trim() == "_\u007f" ? "_DEL" : label.Trim();

        // acarsdec 3.x keeps the registration's leading dots (".N842UA"); 4.x strips them.
        var tail = GetString(root, "tail")?.TrimStart('.').Trim();
        var blockId = GetString(root, "block_id");

        var record = new ExternalDecoderRecord(
            Payload: $"{label} {text}".Trim(),
            Kind: AviationMessageKind.Acars,
            Transport: Transport,
            SourceApp: SourceApp,
            SourceFormat: SourceFormat,
            SourceVersion: version,
            Station: GetString(root, "station_id"),
            Direction: blockId is { Length: 1 } ? (char.IsDigit(blockId[0]) ? "air-to-ground" : "ground-to-air") : null,
            IsValid: true,
            OriginalTimestampUtc: GetTimestamp(root),
            FrequencyMHz: GetNumber(root, "freq") is { } frequency and > 0 and < 1000 ? Math.Round(frequency, 3) : null,
            AircraftIdentifier: string.IsNullOrEmpty(tail) ? null : tail,
            MessageReference: GetString(root, "msgno"),
            AcknowledgementState: GetAcknowledgement(root),
            Label: label,
            BlockId: blockId);

        return new DumpDecoderLine(DumpDecoderLineKind.Message, record, version, null);
    }

    /// <summary>
    /// <c>ack</c> is <c>false</c> for a NAK and otherwise the acknowledged block's character.
    /// </summary>
    private static string? GetAcknowledgement(JsonElement root)
    {
        if (!root.TryGetProperty("ack", out var ack))
        {
            return null;
        }

        return ack.ValueKind switch
        {
            JsonValueKind.False => "NAK",
            JsonValueKind.String when ack.GetString() is { Length: > 0 } value && value != "!" => $"ACK {value}",
            JsonValueKind.String => "NAK",
            _ => null,
        };
    }

    private static DateTimeOffset? GetTimestamp(JsonElement root)
    {
        if (GetNumber(root, "timestamp") is not { } seconds || seconds <= 0 || seconds > 253402300799)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));
    }

    private static double? GetNumber(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number)
                ? number
                : null;
    }

    private static string? GetString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}
