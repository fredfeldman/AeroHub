using System.Text.Json;
using AeroHub.Infrastructure.ExternalDecoders;

namespace AeroHub.Infrastructure.Imports;

/// <summary>
/// Imports a file of acarsdec's own JSON output (one message per line, as written by
/// <c>--output json:file:path=acars.json</c> or <c>-o 4 -l acars.json</c>). Each line goes through
/// <see cref="AcarsdecJsonAdapter"/>, then the same mapper the live decoder uses.
/// </summary>
public sealed class AcarsdecImportMapper(ExternalDecoderImportMapper inner) : IImportRecordMapper<JsonElement>
{
    public string RecordLabel => "acarsdec JSON record";

    public ValueTask<ImportOutcome> MapAsync(JsonElement record, ImportRecordContext context, CancellationToken cancellationToken)
    {
        var line = AcarsdecJsonAdapter.Convert(record);

        return line.Kind switch
        {
            DumpDecoderLineKind.Message => inner.MapAsync(line.Record, context, cancellationToken),
            DumpDecoderLineKind.NoMessage => ValueTask.FromResult(ImportOutcome.Reject("IMPORT_NO_MESSAGE", "acarsdec route record carries no message and was skipped.", "Info")),
            _ => ValueTask.FromResult(ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", $"{line.Problem} The record was quarantined.")),
        };
    }
}
