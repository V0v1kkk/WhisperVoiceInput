using Serilog;
using WhisperVoiceInput.Models;

namespace WhisperVoiceInput.Services;

public static class SettingsLoggingExtensions
{
    public static LoggerConfiguration RedactSettings(this LoggerConfiguration configuration) =>
        configuration.Destructure.ByTransforming<AppSettings>(settings => settings.ToString())
            .Destructure.ByTransforming<ConnectionPreset>(preset => preset.ToString())
            .Destructure.ByTransforming<PostProcessingPreset>(preset => preset.ToString());
}
