using AeroHub.Contracts;

namespace AeroHub.Infrastructure.Imports;

/// <summary>A bundled sample import: where its NDJSON lives and how it identifies itself.</summary>
public sealed record ImportSourceDefinition(string Id, string Name, string Domain, string FileName, string SourceFormat)
{
    public string RelativePath => $"fixtures/imports/{Domain}/{FileName}";

    public ImportStateSnapshot CreateInitialState() => new(Id, Name, SourceState.Offline, SourceFormat, 0, 0, null);
}

/// <summary>
/// Where one NDJSON line came from, for provenance and diagnostics. <paramref name="Origin"/>
/// names the file: the bundled sample's relative path, or "upload:{file name}" for a file the
/// operator chose.
/// </summary>
public readonly record struct ImportRecordContext(ImportSourceDefinition Source, string Origin, int LineNumber)
{
    public string ImportId => Source.Id;

    public string RawReference => $"{Origin}:{LineNumber}";
}

/// <summary>
/// What happened to one record: accepted or quarantined, plus at most one diagnostic.
/// A record can be accepted with a warning (for example a Remote ID observation that was
/// kept but whose position was older than the current track).
/// </summary>
public readonly record struct ImportOutcome(bool Accepted, string Severity, string Code, string Message)
{
    public const string AcceptedCode = "IMPORT_RECORD_ACCEPTED";

    /// <summary>One summary diagnostic per import run, in place of one per accepted record.</summary>
    public const string RunCompletedCode = "IMPORT_RUN_COMPLETED";

    public static ImportOutcome Accept(string message) => new(true, "Info", AcceptedCode, message);

    public static ImportOutcome AcceptWithWarning(string code, string message) => new(true, "Warning", code, message);

    public static ImportOutcome Reject(string code, string message, string severity = "Warning") => new(false, severity, code, message);
}

/// <summary>
/// Turns one deserialized NDJSON record of a domain into domain objects (messages, tracks,
/// observations). The shared pipeline handles reading, size limits, JSON errors, counting and
/// diagnostics. A mapper instance lives for one import run, so it can keep per-run state such
/// as duplicate detection.
/// </summary>
public interface IImportRecordMapper<in TRecord>
{
    /// <summary>How diagnostics name a record of this domain, e.g. "ADS-B import record".</summary>
    string RecordLabel { get; }

    ValueTask<ImportOutcome> MapAsync(TRecord? record, ImportRecordContext context, CancellationToken cancellationToken);
}

/// <summary>Validation rules shared by every import path.</summary>
public static class ImportRules
{
    public const int MaximumRecordBytes = 4096;

    /// <summary>
    /// A decoder's own output, which can embed a large decoded application payload (libacars
    /// ADS-C, CPDLC or MIAM); the same limit the live decoder's stdout has.
    /// </summary>
    public const int MaximumDecoderRecordBytes = 64 * 1024;

    /// <summary>The largest file an operator may upload for one import run.</summary>
    public const long MaximumUploadBytes = 64L * 1024 * 1024;

    // Source timestamps further ahead of the receive time than this are treated as bad
    // clocks: accepting them would pin a track as "newest" and block every real update.
    public static readonly TimeSpan MaximumClockSkew = TimeSpan.FromMinutes(5);

    public static bool IsValidCoordinate(double? latitude, double? longitude)
    {
        return latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;
    }

    public static bool IsTooFarInFuture(DateTimeOffset? sourceTimestamp, DateTimeOffset receivedAtUtc)
    {
        return sourceTimestamp is { } timestamp && timestamp - receivedAtUtc > MaximumClockSkew;
    }

    public static ImportOutcome RejectFutureTimestamp(string subject, DateTimeOffset? sourceTimestamp)
    {
        return ImportOutcome.Reject(
            "IMPORT_TIMESTAMP_IN_FUTURE",
            $"{subject} has timestamp {sourceTimestamp:O}, more than {MaximumClockSkew.TotalMinutes:0} minutes ahead of the receive time, and was quarantined.");
    }
}
