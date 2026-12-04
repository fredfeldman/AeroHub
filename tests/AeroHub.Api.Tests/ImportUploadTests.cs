using System.Net;
using System.Net.Http.Json;
using System.Text;
using AeroHub.Api.Services;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Imports;
using Microsoft.AspNetCore.Http;

namespace AeroHub.Api.Tests;

public class ImportUploadTests
{
    private const string ValidAcarsLine = """{"rawPayload":"2L POS N321QA OUT 1450Z OFF 1503Z","kind":"Acars","sourceApp":"External ACARS App","sourceFormat":"application/x-ndjson; domain=acars","sourceVersion":"sample-1","originalTimestampUtc":"2026-09-07T14:50:00Z","transport":"Imported VHF ACARS","frequencyMHz":136.8}""";

    [Fact]
    public async Task ImportFileAsync_runs_the_domain_pipeline_over_the_uploaded_lines()
    {
        var messageBus = new InMemoryMessageBus();
        var manager = new FileNdjsonImportManager(messageBus, new TestClock(), new AcarsMessageParser(), new InMemoryAircraftTrackStore(new TestClock()), new NullAircraftRegistryLookup());
        using var content = new MemoryStream(Encoding.UTF8.GetBytes($"{ValidAcarsLine}\n\nnot json\n"));

        var result = await manager.ImportFileAsync("local-acars-ndjson", content, @"C:\Users\someone\capture.ndjson");
        var diagnostics = manager.GetDiagnostics(10);

        Assert.Equal(1, result.AcceptedRecords);
        Assert.Equal(1, result.RejectedRecords);
        Assert.Single(messageBus.GetRecent(10));
        // Accepted lines don't each get a diagnostic; the run gets one summary.
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == "IMPORT_RECORD_ACCEPTED");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_RUN_COMPLETED" && diagnostic.RawReference == "upload:capture.ndjson");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_JSON_INVALID" && diagnostic.RawReference == "upload:capture.ndjson:3");
        Assert.Equal(SourceState.Online, manager.GetImports().Single(import => import.Id == "local-acars-ndjson").State);
    }

    [Fact]
    public async Task A_large_upload_lists_only_the_first_rejections_and_a_summary()
    {
        var manager = new FileNdjsonImportManager(new InMemoryMessageBus(), new TestClock(), new AcarsMessageParser(), new InMemoryAircraftTrackStore(new TestClock()), new NullAircraftRegistryLookup());
        var diagnostics = new List<ImportDiagnostic>();
        manager.DiagnosticReceived += (_, diagnostic) => diagnostics.Add(diagnostic);
        var lines = string.Join("\n", Enumerable.Range(0, 500).Select(_ => "not json"));
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(lines));

        var result = await manager.ImportFileAsync("local-acars-ndjson", content, "bad.ndjson");

        Assert.Equal(500, result.RejectedRecords);
        Assert.Equal(50, diagnostics.Count(diagnostic => diagnostic.Code == "IMPORT_JSON_INVALID"));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_DIAGNOSTICS_NOT_LISTED" && diagnostic.Message.StartsWith("450 more"));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_RUN_COMPLETED");
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("tracks\u0007.ndjson", "tracks.ndjson")]
    [InlineData("   ", "file")]
    [InlineData(null, "file")]
    public void Upload_names_are_reduced_to_a_printable_file_name(string? fileName, string expected)
    {
        Assert.Equal(expected, FileNdjsonImportManager.DescribeUploadName(fileName));
    }

    [Fact]
    public void Upload_names_are_truncated()
    {
        Assert.Equal(120, FileNdjsonImportManager.DescribeUploadName(new string('a', 500)).Length);
    }

    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 9, 11, 14, 25, 0, TimeSpan.Zero);
    }

    private sealed class NullAircraftRegistryLookup : IAircraftRegistryLookup
    {
        public bool TryLookup(string hexAddress, out AircraftRegistryEntry entry)
        {
            entry = default;
            return false;
        }
    }
}

public class ImportUploadEndpointTests(AeroHubApiFactory factory) : IClassFixture<AeroHubApiFactory>
{
    [Fact]
    public async Task Uploading_a_file_imports_its_records()
    {
        using var client = factory.CreateClient();
        using var body = new StringContent(
            """{"rawPayload":"2L POS N777UP OUT 1450Z OFF 1503Z","kind":"Acars","sourceApp":"Uploaded","sourceFormat":"application/x-ndjson; domain=acars","sourceVersion":"t","originalTimestampUtc":"2026-09-07T14:50:00Z","transport":"Imported VHF ACARS","frequencyMHz":131.55}""" + "\n",
            Encoding.UTF8,
            "application/x-ndjson");

        var response = await client.PostAsync("/api/imports/local-acars-ndjson/upload?fileName=mine.ndjson", body);
        var result = await response.Content.ReadFromJsonAsync<ImportReplayResult>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, result!.AcceptedRecords);
        Assert.Equal(0, result.RejectedRecords);
    }

    [Theory]
    [InlineData(null, StatusCodes.Status411LengthRequired)]
    [InlineData(ImportRules.MaximumUploadBytes + 1, StatusCodes.Status413PayloadTooLarge)]
    public void Uploads_without_a_length_or_over_the_limit_are_refused_before_reading(long? contentLength, int expectedStatus)
    {
        var refused = Assert.IsAssignableFrom<IStatusCodeHttpResult>(UploadLimits.Check(contentLength));

        Assert.Equal(expectedStatus, refused.StatusCode);
        Assert.Null(UploadLimits.Check(ImportRules.MaximumUploadBytes));
    }

    [Fact]
    public async Task Cross_site_uploads_are_rejected()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/imports/local-acars-ndjson/upload")
        {
            Content = new StringContent("{}\n", Encoding.UTF8, "text/plain"),
        };
        request.Headers.Add("Origin", "https://evil.example");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
