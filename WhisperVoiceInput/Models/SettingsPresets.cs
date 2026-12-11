using System;
using System.Text;

namespace WhisperVoiceInput.Models;

public interface IPresetItem
{
    string Id { get; }
    string Name { get; }
}

public sealed record PresetOption(string Id, string Name) : IPresetItem
{
    public override string ToString() => Name;
}

public sealed record ConnectionPreset : IPresetItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "Default";
    public string ServerAddress { get; init; } = string.Empty;
    public string ApiKey { get; init; } = string.Empty;
    public string Model { get; init; } = "whisper-large";
    public string Language { get; init; } = "en";
    public string Prompt { get; init; } = string.Empty;
    public bool UseJsonTranscriptionResponse { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"{nameof(Id)} = {Id}, ");
        builder.Append($"{nameof(Name)} = {Name}, ");
        builder.Append($"{nameof(ServerAddress)} = {ServerAddress}, ");
        builder.Append($"{nameof(ApiKey)} = [REDACTED], ");
        builder.Append($"{nameof(Model)} = {Model}, ");
        builder.Append($"{nameof(Language)} = {Language}, ");
        builder.Append($"{nameof(UseJsonTranscriptionResponse)} = {UseJsonTranscriptionResponse}");
        return true;
    }
}

public sealed record PostProcessingPreset : IPresetItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "Default";
    public string PostProcessingApiUrl { get; init; } = "https://api.openai.com/v1/chat/completions";
    public string PostProcessingModelName { get; init; } = "gpt-3.5-turbo";
    public string PostProcessingApiKey { get; init; } = string.Empty;
    public string PostProcessingPrompt { get; init; } = string.Empty;
    public bool DatasetSavingEnabled { get; init; }
    public string DatasetFilePath { get; init; } = string.Empty;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"{nameof(Id)} = {Id}, ");
        builder.Append($"{nameof(Name)} = {Name}, ");
        builder.Append($"{nameof(PostProcessingApiUrl)} = {PostProcessingApiUrl}, ");
        builder.Append($"{nameof(PostProcessingModelName)} = {PostProcessingModelName}, ");
        builder.Append($"{nameof(PostProcessingApiKey)} = [REDACTED], ");
        builder.Append($"{nameof(DatasetSavingEnabled)} = {DatasetSavingEnabled}");
        return true;
    }
}
