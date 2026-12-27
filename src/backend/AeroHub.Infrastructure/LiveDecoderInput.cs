using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure.Imports;

namespace AeroHub.Infrastructure;

/// <summary>
/// Live input from programs that decode ACARS, VDL2 and HFDL themselves. Messages take the same
/// path as those of a launched decoder; positions update aircraft tracks at the time the
/// aircraft reported, not the time they arrive.
/// </summary>
public sealed class LiveDecoderInput(
    IMessageBus messageBus,
    IClock clock,
    IAcarsMessageParser acarsMessageParser,
    IAircraftTrackStore aircraftTrackStore,
    IAircraftRegistryLookup aircraftRegistryLookup,
    IMessageSequence messageSequence) : ILiveDecoderInput
{
    public const int MaximumRecordsPerBatch = 1000;

    private const string SourceId = "live-decoder-input";
    private const string SourceFormat = "application/json; domain=live-decoder";
    private const string ApproximatePrefix = "Approximate ";
    private const int MaximumTextLength = 16 * 1024;
    private const int MaximumNameLength = 60;
    private const int MaximumProblems = 10;
    private const int DuplicateWindow = 2000;
    private static readonly TimeSpan DuplicateMaxAge = TimeSpan.FromMinutes(2);

    // Several programs may send at once. The mapper's duplicate memory is shared on purpose:
    // two receivers that hear the same message send it once each.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ExternalDecoderImportMapper _mapper = new(
        messageBus, clock, acarsMessageParser, aircraftTrackStore, messageSequence, SourceId, nameof(LiveDecoderInput), DuplicateWindow, DuplicateMaxAge);

    private long _records;

    public async Task<LiveDecoderBatchResult> AcceptAsync(LiveDecoderBatch batch, CancellationToken cancellationToken = default)
    {
        var messages = batch.Messages ?? [];
        var positions = batch.Positions ?? [];

        if (messages.Count + positions.Count > MaximumRecordsPerBatch)
        {
            throw new InvalidOperationException($"A batch may hold at most {MaximumRecordsPerBatch} records.");
        }

        var app = Name(batch.SourceApp) ?? "external program";
        var source = new ImportSourceDefinition(SourceId, Name(batch.SourceName) ?? app, "acars", "live", SourceFormat);
        var tally = new Tally();

        await _gate.WaitAsync(cancellationToken);

        try
        {
            foreach (var message in messages)
            {
                await AcceptMessageAsync(message, app, source, tally, cancellationToken);
            }

            AcceptPositions(positions, app, source, tally);
        }
        finally
        {
            _gate.Release();
        }

        return new LiveDecoderBatchResult(tally.Messages, tally.Duplicates, tally.Positions, tally.Skipped, tally.Rejected, tally.Problems);
    }

    private async Task AcceptMessageAsync(LiveDecoderMessage? message, string app, ImportSourceDefinition source, Tally tally, CancellationToken cancellationToken)
    {
        if (Name(message?.Label) is not { } label || message!.Text is { Length: > MaximumTextLength })
        {
            tally.Reject("Message without a label, or with too long a text.");
            return;
        }

        if (ImportRules.IsTooFarInFuture(message.HeardAtUtc, clock.UtcNow))
        {
            tally.Reject($"Message with time {message.HeardAtUtc:O}, which is in the future.");
            return;
        }

        var outcome = await _mapper.MapAsync(
            new ExternalDecoderRecord(
                Payload: $"{label} {message.Text}".Trim(),
                Kind: AviationMessageKind.Acars,
                Transport: Name(message.Transport) ?? "ACARS",
                SourceApp: app,
                SourceFormat: SourceFormat,
                SourceVersion: null,
                Station: null,
                Direction: Name(message.Direction),
                IsValid: true,
                OriginalTimestampUtc: message.HeardAtUtc,
                FrequencyMHz: message.FrequencyMHz is > 0 and < 100_000 ? message.FrequencyMHz : null,
                AircraftIdentifier: Name(message.Registration),
                MessageReference: Name(message.MessageNumber),
                Label: label,
                BlockId: Name(message.BlockId)),
            Context(source),
            cancellationToken);

        if (outcome.Accepted)
        {
            tally.Messages++;
        }
        else if (outcome.Code == ExternalDecoderImportMapper.DuplicateRecordCode)
        {
            tally.Duplicates++;
        }
        else
        {
            tally.Reject(outcome.Message);
        }
    }

    private void AcceptPositions(IReadOnlyList<LiveDecoderPosition?> positions, string app, ImportSourceDefinition source, Tally tally)
    {
        if (positions.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var tracks = new Dictionary<string, AircraftTrackSnapshot>(StringComparer.OrdinalIgnoreCase);

        foreach (var track in aircraftTrackStore.GetCurrentTracks())
        {
            tracks[track.AircraftIdentifier] = track;
        }

        // Oldest first: a track doesn't take a position older than the one it has.
        foreach (var position in positions.OrderBy(position => position?.AtUtc))
        {
            if (position?.AtUtc is not { } at || !ImportRules.IsValidCoordinate(position.Latitude, position.Longitude))
            {
                tally.Reject("Position without a time or valid coordinates.");
                continue;
            }

            if (ImportRules.IsTooFarInFuture(at, now))
            {
                tally.Reject($"Position with time {at:O}, which is in the future.");
                continue;
            }

            if (CreateTrack(position, at.ToUniversalTime(), now, app, source, tracks) is not { } track)
            {
                tally.Reject("Position that names no aircraft.");
                continue;
            }

            // A tenth of a degree is up to 11 km: it would make a track that others keep precisely jump about.
            var hasPrecise = tracks.TryGetValue(track.AircraftIdentifier, out var current)
                && current.Latitude is not null
                && !current.SourceType.StartsWith(ApproximatePrefix, StringComparison.Ordinal);

            if ((position.IsApproximate && hasPrecise) || !aircraftTrackStore.Upsert(track))
            {
                tally.Skipped++;
                continue;
            }

            tracks[track.AircraftIdentifier] = track;
            tally.Positions++;
        }
    }

    private AircraftTrackSnapshot? CreateTrack(
        LiveDecoderPosition position,
        DateTimeOffset at,
        DateTimeOffset now,
        string app,
        ImportSourceDefinition source,
        Dictionary<string, AircraftTrackSnapshot> tracks)
    {
        var hex = position.IcaoAddress?.Trim() is { Length: 6 } address && address.All(char.IsAsciiHexDigit) ? address.ToUpperInvariant() : null;
        var registration = Name(position.Registration);
        var flight = Name(position.Flight);

        // ACARS and HFDL often know only the registration. If a track has the address with it,
        // such as one from ADS-B, it is the same aircraft.
        var identifier = hex
            ?? (registration is null ? null : tracks.Values.FirstOrDefault(track => SameRegistration(track.Registration, registration))?.AircraftIdentifier ?? registration)
            ?? flight;

        if (identifier is null)
        {
            return null;
        }

        var known = tracks.GetValueOrDefault(identifier);
        var entry = default(AircraftRegistryEntry);

        if (identifier.Length == 6 && identifier.All(char.IsAsciiHexDigit))
        {
            aircraftRegistryLookup.TryLookup(identifier, out entry);
        }

        var report = Name(position.Report) ?? "Position";
        var transport = Name(position.Transport) ?? "ACARS";

        return new AircraftTrackSnapshot(
            identifier,
            at,
            position.Latitude,
            position.Longitude,
            position.AltitudeFeet is { } feet && double.IsFinite(feet) ? feet : null,
            SourceId,
            ParserConfidence.Observed,
            flight ?? known?.Callsign,
            null,
            null,
            $"{(position.IsApproximate ? ApproximatePrefix : string.Empty)}{report} over {transport}",
            $"live-{identifier}",
            false,
            new IngestionProvenance(
                IngestionPath.ExternalProcess,
                SourceId,
                source.Name,
                app,
                SourceFormat,
                nameof(LiveDecoderInput),
                "0.1.0",
                at,
                now,
                Context(source).RawReference),
            EmitterCategory: known?.EmitterCategory,
            AircraftType: known?.AircraftType ?? entry.IcaoTypeCode,
            Registration: registration ?? known?.Registration ?? entry.Registration,
            OperatorName: known?.OperatorName ?? entry.Operator,
            IsMilitary: known?.IsMilitary ?? entry.IsMilitary);
    }

    private ImportRecordContext Context(ImportSourceDefinition source) => new(source, "live", (int)(Interlocked.Increment(ref _records) % int.MaxValue));

    private static bool SameRegistration(string? one, string other) =>
        one is not null && string.Equals(one.Replace("-", string.Empty), other.Replace("-", string.Empty), StringComparison.OrdinalIgnoreCase);

    /// <summary>A short name as another program gave it, without control characters; null when nothing is left.</summary>
    private static string? Name(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var name = new string(text.Where(character => !char.IsControl(character)).Take(MaximumNameLength).ToArray()).Trim();
        return name.Length == 0 ? null : name;
    }

    private sealed class Tally
    {
        public int Messages { get; set; }

        public int Duplicates { get; set; }

        public int Positions { get; set; }

        public int Skipped { get; set; }

        public int Rejected { get; private set; }

        public List<string> Problems { get; } = [];

        public void Reject(string why)
        {
            Rejected++;

            if (Problems.Count < MaximumProblems)
            {
                Problems.Add(why);
            }
        }
    }
}
