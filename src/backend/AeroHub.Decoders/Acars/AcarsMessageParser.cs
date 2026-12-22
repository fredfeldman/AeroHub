using System.Text.RegularExpressions;
using AeroHub.Contracts;

namespace AeroHub.Decoders.Acars;

public sealed partial class AcarsMessageParser : IAcarsMessageParser
{
    public NormalizedAviationMessage Parse(AcarsParserInput input)
    {
        var rawPayload = input.RawPayload ?? string.Empty;
        var trimmedPayload = rawPayload.Trim();
        var warnings = new List<AviationWarning>();

        if (trimmedPayload.Length == 0)
        {
            warnings.Add(new AviationWarning("ACARS_EMPTY_PAYLOAD", "ACARS payload is empty.", "Error"));
            return CreateMessage(input, null, null, null, "Malformed", null, ParserConfidence.Unknown, "Malformed ACARS payload", rawPayload, null, warnings);
        }

        if (ContainsUnsupportedCharacters(rawPayload))
        {
            warnings.Add(new AviationWarning("ACARS_UNSUPPORTED_CHARACTER", "Payload contains non-printable characters; raw text was preserved.", "Warning"));
        }

        var tokenMatches = TokenExpression().Matches(trimmedPayload);
        var tokens = tokenMatches.Select(match => match.Value).ToArray();
        var label = !string.IsNullOrWhiteSpace(input.KnownLabel) && tokens.Length > 0 && string.Equals(tokens[0], input.KnownLabel, StringComparison.Ordinal)
            ? input.KnownLabel
            : tokens.Length > 0 && IsLabel(tokens[0]) ? tokens[0].ToUpperInvariant() : null;

        if (label is null)
        {
            warnings.Add(new AviationWarning("ACARS_MISSING_LABEL", "Payload does not start with a valid two-character ACARS label.", "Warning"));
            return CreateMessage(input, null, null, null, "Unknown", AircraftIdentifier(input, tokens), ParserConfidence.Unknown, "ACARS message with missing label", rawPayload, trimmedPayload, warnings);
        }

        var secondToken = tokens.Skip(1).FirstOrDefault();
        var sublabel = IsSublabel(secondToken) ? secondToken : null;
        var preamble = IsPreamble(secondToken) ? secondToken : null;
        var aircraftIdentifier = AircraftIdentifier(input, tokens);
        var profile = Classify(label, sublabel, preamble);

        if (profile.Warning is not null)
        {
            warnings.Add(profile.Warning);
        }

        var summary = BuildSummary(label, sublabel, preamble, profile.Category, aircraftIdentifier, profile.Confidence);
        // From where the second token starts (searching for its text could match inside the label).
        var unconsumedText = tokens.Length > 1 ? trimmedPayload[tokenMatches[1].Index..] : null;

        return CreateMessage(input, label, sublabel, preamble, profile.Category, aircraftIdentifier, profile.Confidence, summary, rawPayload, unconsumedText, warnings);
    }

    private static NormalizedAviationMessage CreateMessage(
        AcarsParserInput input,
        string? label,
        string? sublabel,
        string? preamble,
        string category,
        string? aircraftIdentifier,
        ParserConfidence confidence,
        string summary,
        string rawPayload,
        string? unconsumedText,
        IReadOnlyList<AviationWarning> warnings)
    {
        return new NormalizedAviationMessage(
            $"{input.Provenance.SourceId}-acars-{input.Sequence}",
            input.Sequence,
            input.ReceivedAtUtc,
            AviationMessageKind.Acars,
            summary,
            new AcarsMessageDetails(label, sublabel, preamble, category, rawPayload, unconsumedText),
            aircraftIdentifier,
            input.Transport,
            input.FrequencyMHz,
            confidence,
            input.Provenance,
            rawPayload,
            warnings);
    }

    private static (string Category, ParserConfidence Confidence, AviationWarning? Warning) Classify(string label, string? sublabel, string? preamble)
    {
        return label switch
        {
            "2L" => ("OOOI/position candidate", ParserConfidence.Candidate, null),
            "44" => ("OOOI/position candidate", ParserConfidence.Candidate, null),
            "4J" => ("Position/weather candidate", ParserConfidence.Candidate, null),
            "40" => ("Operational/free text candidate", ParserConfidence.Candidate, null),
            "H1" when string.Equals(sublabel, "POS", StringComparison.OrdinalIgnoreCase) => ("Position candidate", ParserConfidence.Candidate, null),
            "H1" when string.Equals(preamble, "#DFB", StringComparison.OrdinalIgnoreCase) => ("Weather/operational observed", ParserConfidence.Observed, null),
            "H1" => ("H1 application observed", ParserConfidence.Observed, null),
            "SQ" => ("Squitter/status observed", ParserConfidence.Observed, null),
            "MA" => ("Media/MIAM observed", ParserConfidence.Observed, null),
            "_d" or "_DEL" => ("General response observed", ParserConfidence.Observed, null),
            _ => ("Unknown", ParserConfidence.Unknown, new AviationWarning("ACARS_UNKNOWN_LABEL", $"ACARS label '{label}' is not recognized by the starter parser.", "Info"))
        };
    }

    private static string BuildSummary(string label, string? sublabel, string? preamble, string category, string? aircraftIdentifier, ParserConfidence confidence)
    {
        var discriminator = sublabel ?? preamble;
        var target = aircraftIdentifier is null ? "unknown aircraft" : aircraftIdentifier;
        var labelText = discriminator is null ? label : $"{label}/{discriminator}";
        return $"ACARS {labelText} {category} for {target} ({confidence})";
    }

    private static bool IsLabel(string token)
    {
        return token.Length == 2 && token.All(char.IsLetterOrDigit);
    }

    private static bool IsSublabel(string? token)
    {
        return token is { Length: >= 2 and <= 4 } && token.All(char.IsLetterOrDigit);
    }

    private static bool IsPreamble(string? token)
    {
        return token is { Length: >= 2 } && token[0] == '#';
    }

    /// <summary>
    /// The aircraft the decoder reported (it read the registration or address from the frame
    /// header) wins; the payload is only searched when there is none, because free text is
    /// full of tokens that look like identifiers (times, report values, words like NONE).
    /// </summary>
    private static string? AircraftIdentifier(AcarsParserInput input, IEnumerable<string> tokens)
    {
        return string.IsNullOrWhiteSpace(input.KnownAircraftIdentifier) ? ExtractAircraftIdentifier(tokens) : input.KnownAircraftIdentifier;
    }

    private static string? ExtractAircraftIdentifier(IEnumerable<string> tokens)
    {
        return tokens.FirstOrDefault(token => RegistrationExpression().IsMatch(token) || IcaoExpression().IsMatch(token));
    }

    private static bool ContainsUnsupportedCharacters(string text)
    {
        return text.Any(character => character is < ' ' and not '\r' and not '\n' and not '\t' || character > '~');
    }

    [GeneratedRegex("\\S+")]
    private static partial Regex TokenExpression();

    // A US N-number: N, a non-zero digit, up to four more digits, then at most two letters (no I or O).
    [GeneratedRegex("^N(?=.{1,5}$)[1-9][0-9]{0,4}[A-HJ-NP-Z]{0,2}$", RegexOptions.IgnoreCase)]
    private static partial Regex RegistrationExpression();

    // Six hex digits with at least one letter: an all-digit token is far more often a time or a value.
    [GeneratedRegex("^(?=.*[A-F])[A-F0-9]{6}$", RegexOptions.IgnoreCase)]
    private static partial Regex IcaoExpression();
}