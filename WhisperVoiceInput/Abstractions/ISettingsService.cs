using System;
using WhisperVoiceInput.Models;

namespace WhisperVoiceInput.Abstractions;

public interface ISettingsService
{
    IObservable<AppSettings> Settings { get; }
    AppSettings CurrentSettings { get; }
    int LogBufferCapacity { get; }
    bool PostProcessingEnabled { get; set; }
    bool SelectConnectionPreset(string presetId);
    bool SelectPostProcessingPreset(string presetId);
}