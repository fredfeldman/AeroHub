using AeroHub.Contracts;

namespace AeroHub.Core;

public interface ISettingsStore
{
    event EventHandler<DecoderSettings>? SettingsChanged;

    DecoderSettings GetSettings();

    DecoderSettings UpdateSettings(DecoderSettings settings);

    /// <summary>
    /// Applies <paramref name="update"/> to the current settings and saves the result as one
    /// step, so components that each own a section (feeders, decoders, hardware, dump1090)
    /// can't overwrite each other's changes with a stale copy.
    /// </summary>
    DecoderSettings UpdateSettings(Func<DecoderSettings, DecoderSettings> update);
}
