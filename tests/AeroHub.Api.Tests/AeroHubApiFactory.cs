using AeroHub.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AeroHub.Api.Tests;

/// <summary>
/// Hosts the real API in-process with its data directory redirected to a throwaway
/// temp folder, so integration tests never touch the operator's real settings or store.
/// </summary>
public sealed class AeroHubApiFactory : WebApplicationFactory<Program>
{
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "aerohub-api-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting(AeroHubDataDirectory.ConfigurationKey, DataDirectory);
        builder.UseSetting("Storage:Retention:Enabled", "false");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp folder.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
