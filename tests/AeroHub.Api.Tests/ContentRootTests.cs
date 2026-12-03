using AeroHub.Api.Services;

namespace AeroHub.Api.Tests;

public sealed class ContentRootTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aerohub-content-root-tests", Guid.NewGuid().ToString("N"));
    private readonly string _current;
    private readonly string _appFolder;

    public ContentRootTests()
    {
        _current = Directory.CreateDirectory(Path.Combine(_root, "cwd")).FullName;
        _appFolder = Directory.CreateDirectory(Path.Combine(_root, "app")).FullName;
    }

    [Fact]
    public void Keeps_the_default_when_the_current_directory_has_settings()
    {
        File.WriteAllText(Path.Combine(_current, AeroHubContentRoot.SettingsFileName), "{}");
        File.WriteAllText(Path.Combine(_appFolder, AeroHubContentRoot.SettingsFileName), "{}");

        Assert.Null(AeroHubContentRoot.Resolve(_current, _appFolder));
    }

    [Fact]
    public void Uses_the_app_folder_when_launched_from_elsewhere()
    {
        File.WriteAllText(Path.Combine(_appFolder, AeroHubContentRoot.SettingsFileName), "{}");

        Assert.Equal(_appFolder, AeroHubContentRoot.Resolve(_current, _appFolder));
    }

    [Fact]
    public void Keeps_the_default_when_neither_folder_has_settings()
    {
        Assert.Null(AeroHubContentRoot.Resolve(_current, _appFolder));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
