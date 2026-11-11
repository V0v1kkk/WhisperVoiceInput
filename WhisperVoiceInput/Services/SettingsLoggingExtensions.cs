using Serilog;
using WhisperVoiceInput.Models;

namespace WhisperVoiceInput.Services;

public static class SettingsLoggingExtensions
{
    public static LoggerConfiguration RedactSettings(this LoggerConfiguration configuration) =>
        configuration.Destructure.ByTransforming<AppSettings>(settings => settings.ToString());
}
