using AeroHub.Contracts;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void JsonSettingsStore_creates_defaults_and_persists_updates()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonSettingsStore(testDirectory.Path);

        var initial = store.GetSettings();
        Assert.Equal(576, initial.Wefax.Ioc);
        Assert.Equal(120, initial.Wefax.LineRateRpm);
        Assert.False(initial.Wefax.IsInverted);

        var updated = store.UpdateSettings(initial with
        {
            Wefax = initial.Wefax with { IsInverted = true, SlantCorrection = 1.5 },
            StaleTrackTimeoutMinutes = 20
        });

        Assert.True(updated.Wefax.IsInverted);
        Assert.Equal(1.5, updated.Wefax.SlantCorrection);
        Assert.Equal(20, updated.StaleTrackTimeoutMinutes);

        var reloaded = new JsonSettingsStore(testDirectory.Path);
        var reloadedSettings = reloaded.GetSettings();

        Assert.True(reloadedSettings.Wefax.IsInverted);
        Assert.Equal(1.5, reloadedSettings.Wefax.SlantCorrection);
        Assert.Equal(20, reloadedSettings.StaleTrackTimeoutMinutes);
    }

    [Fact]
    public void JsonSettingsStore_keeps_external_decoder_launch_settings()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonSettingsStore(testDirectory.Path);

        store.UpdateSettings(store.GetSettings() with
        {
            ExternalDecoders = [new ExternalDecoderSettings("dumpvdl2", @"C:\sdr\dumpvdl2.exe", "--rtlsdr 0 136975000", AutoStart: true)],
        });

        var reloaded = new JsonSettingsStore(testDirectory.Path).GetSettings();

        var decoder = Assert.Single(reloaded.ExternalDecoders!);
        Assert.Equal(@"C:\sdr\dumpvdl2.exe", decoder.ExecutablePath);
        Assert.Equal("--rtlsdr 0 136975000", decoder.Arguments);
        Assert.True(decoder.AutoStart);
    }

    [Fact]
    public void JsonSettingsStore_falls_back_to_backup_if_primary_is_corrupt()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonSettingsStore(testDirectory.Path);

        store.UpdateSettings(store.GetSettings() with
        {
            Wefax = new WefaxDecoderSettings(IsInverted: true, SlantCorrection: -2.0, Ioc: 576, LineRateRpm: 120)
        });

        var primaryPath = Path.Combine(testDirectory.Path, "settings.json");
        var backupPath = Path.Combine(testDirectory.Path, "settings.json.backup");

        Assert.True(File.Exists(primaryPath));
        Assert.True(File.Exists(backupPath));

        // Corrupt primary file
        File.WriteAllText(primaryPath, "{ corrupt json ... ");

        var reloaded = new JsonSettingsStore(testDirectory.Path);
        var settings = reloaded.GetSettings();

        Assert.True(settings.Wefax.IsInverted);
        Assert.Equal(-2.0, settings.Wefax.SlantCorrection);
    }

    [Fact]
    public void JsonSettingsStore_persists_and_sanitizes_remote_id_feed_settings()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonSettingsStore(testDirectory.Path);

        store.UpdateSettings(store.GetSettings() with
        {
            RemoteIdFeed = new RemoteIdFeedSettings("http://droneaware-node:5000/", "api/detections", "/events", AutoConnect: true)
        });

        var reloaded = new JsonSettingsStore(testDirectory.Path).GetSettings();
        Assert.Equal("http://droneaware-node:5000", reloaded.RemoteIdFeed?.BaseUrl);
        Assert.Equal("/api/detections", reloaded.RemoteIdFeed?.SnapshotPath);
        Assert.True(reloaded.RemoteIdFeed?.AutoConnect);

        var sanitized = store.UpdateSettings(store.GetSettings() with
        {
            RemoteIdFeed = new RemoteIdFeedSettings("file:///etc/passwd", "/\\\\attacker/path", "/events", AutoConnect: true)
        });
        Assert.Null(sanitized.RemoteIdFeed?.BaseUrl);
        Assert.Equal("/api/detections", sanitized.RemoteIdFeed?.SnapshotPath);
        Assert.False(sanitized.RemoteIdFeed?.AutoConnect);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aerohub-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    [Fact]
    public async Task Concurrent_section_updates_do_not_overwrite_each_other()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonSettingsStore(testDirectory.Path);
        var updates = Enumerable.Range(1, 40).Select(index => Task.Run(() => store.UpdateSettings(current => current with
        {
            ExternalDecoders = [.. current.ExternalDecoders ?? [], new ExternalDecoderSettings($"decoder-{index}", "x", string.Empty)],
        })));

        await Task.WhenAll(updates);

        Assert.Equal(40, store.GetSettings().ExternalDecoders!.Count);
        Assert.Equal(40, new JsonSettingsStore(testDirectory.Path).GetSettings().ExternalDecoders!.Count);
    }
}
