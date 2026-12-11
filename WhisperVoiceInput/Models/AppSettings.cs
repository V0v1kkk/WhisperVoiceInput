using System;
using System.Text;

namespace WhisperVoiceInput.Models;

public record AppSettings
{
    // Whisper Transcription Settings
    public string ServerAddress { get; init; } = string.Empty;
    public string ApiKey { get; init; } = string.Empty;
    public string Model { get; init; } = "whisper-large";
    public string Language { get; init; } = "en";
    public string Prompt { get; init; } = string.Empty;
    public bool UseJsonTranscriptionResponse { get; init; }
    
    // Audio Recording Settings
    public bool SaveAudioFile { get; init; }
    public string AudioFilePath { get; init; } = string.Empty;
    public bool UseWavFormat { get; init; } = false; // true = WAV, false = MP3
    public bool KeepLastRecording { get; init; } = false;
    
    // Preferred audio capture device (OpenAL device specifier). Empty = system default
    public string PreferredCaptureDevice { get; init; } = string.Empty;
    
    // Output Settings
    public ResultOutputType OutputType { get; init; } = ResultOutputType.ClipboardAvaloniaApi;
    public ResultOutputType WaylandImeFallbackType { get; init; } = ResultOutputType.ClipboardAvaloniaApi;
    public bool WaylandImeAlwaysRunFallback { get; init; }
    
    // Post-Processing Settings
    public bool PostProcessingEnabled { get; init; } = false;
    public string PostProcessingApiUrl { get; init; } = "https://api.openai.com/v1/chat/completions";
    public string PostProcessingModelName { get; init; } = "gpt-3.5-turbo";
    public string PostProcessingApiKey { get; init; } = string.Empty;
    public string PostProcessingPrompt { get; init; } = "You are a helpful assistant that improves transcribed text. " +
        "Fix any obvious transcription errors, improve punctuation and capitalization, " +
        "but preserve the original meaning and content. " +
        "Return only the corrected text without any additional commentary.";

    // Dataset Saving Settings (depend on post-processing)
    public bool DatasetSavingEnabled { get; init; } = false;
    public string DatasetFilePath { get; init; } = string.Empty;

    // Safety Timeouts (optional, in minutes; <= 0 disables)
    public int RecordingTimeoutMinutes { get; init; } = -1;
    public int TranscribingTimeoutMinutes { get; init; } = -1;
    public int PostProcessingTimeoutMinutes { get; init; } = -1;

    // Completion Hook Settings
    // Runs a shell command after transcription (or post-processing, if enabled) succeeds.
    // Shell is auto-detected: $SHELL on Linux/macOS, COMSPEC on Windows.
    // Use {{RESULT}} placeholder in the command to insert the transcription result (shell-escaped).
    public bool CompletionHookEnabled { get; init; } = false;
    public string CompletionHookCommand { get; init; } = string.Empty;

    // Global Hotkey Settings
    // Stored as text like "Ctrl+Alt+W"; empty string disables unless explicitly enabled flag is true
    public bool GlobalHotkeyEnabled { get; init; } = false;
    public string GlobalHotkey { get; init; } = string.Empty;

    // In-memory log buffer capacity (not exposed in UI)
    public int LogBufferCapacity { get; init; } = 100;

    // Presets
    public EquatableList<ConnectionPreset> ConnectionPresets { get; init; } = EquatableList<ConnectionPreset>.Empty;
    public string ActiveConnectionPresetId { get; init; } = string.Empty;
    public EquatableList<PostProcessingPreset> PostProcessingPresets { get; init; } = EquatableList<PostProcessingPreset>.Empty;
    public string ActivePostProcessingPresetId { get; init; } = string.Empty;

    // Akka includes constructor arguments in actor initialization exceptions.
    // Keep diagnostic output limited to connection details and non-sensitive flags.
    protected virtual bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"{nameof(ServerAddress)} = {ServerAddress}, ");
        builder.Append($"{nameof(ApiKey)} = [REDACTED], ");
        builder.Append($"{nameof(Model)} = {Model}, ");
        builder.Append($"{nameof(Language)} = {Language}, ");
        builder.Append($"{nameof(UseJsonTranscriptionResponse)} = {UseJsonTranscriptionResponse}, ");
        builder.Append($"{nameof(PostProcessingEnabled)} = {PostProcessingEnabled}, ");
        builder.Append($"{nameof(PostProcessingApiUrl)} = {PostProcessingApiUrl}, ");
        builder.Append($"{nameof(PostProcessingModelName)} = {PostProcessingModelName}, ");
        builder.Append($"{nameof(PostProcessingApiKey)} = [REDACTED]");
        return true;
    }
}
