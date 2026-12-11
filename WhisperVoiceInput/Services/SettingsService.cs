using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ReactiveUI;
using Serilog;
using WhisperVoiceInput.Abstractions;
using WhisperVoiceInput.Models;

namespace WhisperVoiceInput.Services;

public class SettingsService : ReactiveObject, IDisposable, ISettingsService
{
    public const int MaxPresetNameLength = 80;

    private static readonly JsonSerializerOptions SaveJsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly ILogger _logger;
    private readonly string? _settingsFilePath;
    private readonly Lock _updateLock = new();
    private readonly SemaphoreSlim _saveSemaphore = new(1, 1);
    private readonly BehaviorSubject<AppSettings> _settingsSubject;
    private readonly IDisposable _saveSubscription;
    private volatile AppSettings _settings;
    private volatile AppSettings? _lastSavedSettings;
    private int _disposed;

    public SettingsService(ILogger logger, string? settingsFilePath = null)
    {
        _logger = logger.ForContext<SettingsService>();
        _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath) ? null : settingsFilePath;

        var defaultSettings = new AppSettings
        {
            ServerAddress = "http://localhost:5000",
            ApiKey = string.Empty,
            Model = "whisper-large",
            Language = "en",
            Prompt = string.Empty,
            UseJsonTranscriptionResponse = false,
            SaveAudioFile = false,
            AudioFilePath = string.Empty,
            UseWavFormat = false,
            PreferredCaptureDevice = string.Empty,
            OutputType = ResultOutputType.ClipboardAvaloniaApi,
            PostProcessingEnabled = false,
            PostProcessingApiUrl = "http://localhost:11434",
            PostProcessingModelName = "llama3.2",
            PostProcessingApiKey = string.Empty,
            PostProcessingPrompt = "Improve and format the following text:",
            DatasetSavingEnabled = false,
            DatasetFilePath = string.Empty,
            RecordingTimeoutMinutes = -1,
            TranscribingTimeoutMinutes = -1,
            PostProcessingTimeoutMinutes = -1,
            CompletionHookEnabled = false,
            CompletionHookCommand = string.Empty,
            GlobalHotkeyEnabled = false,
            GlobalHotkey = string.Empty
        };

        _settings = NormalizePresets(defaultSettings);
        _lastSavedSettings = null;
        _settingsSubject = new BehaviorSubject<AppSettings>(_settings);

        // Load settings first
        LoadSettings();

        // Then set up throttled save subscription to avoid triggering on initial load
        _saveSubscription = _settingsSubject
            .Throttle(TimeSpan.FromMilliseconds(500))
            .DistinctUntilChanged()
            .Subscribe(async void (settings) =>
            {
                try
                {
                    await SaveSettingsAsync(settings);
                }
                catch (Exception e)
                {
                    _logger.Error(e, "Failed to save settings");
                }
            });
    }

    // Observable settings for actor system
    public IObservable<AppSettings> Settings => _settingsSubject.AsObservable();

    // Current settings snapshot (volatile atomic reference read)
    public AppSettings CurrentSettings => _settings;

    public EquatableList<ConnectionPreset> ConnectionPresets => _settings.ConnectionPresets;

    public string ActiveConnectionPresetId => _settings.ActiveConnectionPresetId;

    public EquatableList<PostProcessingPreset> PostProcessingPresets => _settings.PostProcessingPresets;

    public string ActivePostProcessingPresetId => _settings.ActivePostProcessingPresetId;

    // Individual properties with change notification and thread safety
    public string ServerAddress
    {
        get => _settings.ServerAddress;
        set => ApplySettingsMutation(s => UpdateActiveConnectionPreset(s, p => p with { ServerAddress = value ?? string.Empty }));
    }

    public string ApiKey
    {
        get => _settings.ApiKey;
        set => ApplySettingsMutation(s => UpdateActiveConnectionPreset(s, p => p with { ApiKey = value ?? string.Empty }));
    }

    public string Model
    {
        get => _settings.Model;
        set => ApplySettingsMutation(s => UpdateActiveConnectionPreset(s, p => p with { Model = value ?? string.Empty }));
    }

    public string Language
    {
        get => _settings.Language;
        set => ApplySettingsMutation(s => UpdateActiveConnectionPreset(s, p => p with { Language = value ?? string.Empty }));
    }

    public string Prompt
    {
        get => _settings.Prompt;
        set => ApplySettingsMutation(s => UpdateActiveConnectionPreset(s, p => p with { Prompt = value ?? string.Empty }));
    }

    public bool UseJsonTranscriptionResponse
    {
        get => _settings.UseJsonTranscriptionResponse;
        set => ApplySettingsMutation(s => UpdateActiveConnectionPreset(s, p => p with { UseJsonTranscriptionResponse = value }));
    }

    public bool SaveAudioFile
    {
        get => _settings.SaveAudioFile;
        set => ApplySettingsMutation(s => s with { SaveAudioFile = value });
    }

    public string AudioFilePath
    {
        get => _settings.AudioFilePath;
        set => ApplySettingsMutation(s => s with { AudioFilePath = value ?? string.Empty });
    }

    public bool UseWavFormat
    {
        get => _settings.UseWavFormat;
        set => ApplySettingsMutation(s => s with { UseWavFormat = value });
    }

    public bool KeepLastRecording
    {
        get => _settings.KeepLastRecording;
        set => ApplySettingsMutation(s => s with { KeepLastRecording = value });
    }

    public string PreferredCaptureDevice
    {
        get => _settings.PreferredCaptureDevice;
        set => ApplySettingsMutation(s => s with { PreferredCaptureDevice = value ?? string.Empty });
    }

    public ResultOutputType OutputType
    {
        get => _settings.OutputType;
        set => ApplySettingsMutation(s => s with { OutputType = value });
    }

    public ResultOutputType WaylandImeFallbackType
    {
        get => _settings.WaylandImeFallbackType;
        set => ApplySettingsMutation(s => s with { WaylandImeFallbackType = value });
    }

    public bool WaylandImeAlwaysRunFallback
    {
        get => _settings.WaylandImeAlwaysRunFallback;
        set => ApplySettingsMutation(s => s with { WaylandImeAlwaysRunFallback = value });
    }

    // Post-processing properties
    public bool PostProcessingEnabled
    {
        get => _settings.PostProcessingEnabled;
        set => ApplySettingsMutation(s => s with { PostProcessingEnabled = value });
    }

    public string PostProcessingApiUrl
    {
        get => _settings.PostProcessingApiUrl;
        set => ApplySettingsMutation(s => UpdateActivePostProcessingPreset(s, p => p with { PostProcessingApiUrl = value ?? string.Empty }));
    }

    public string PostProcessingModelName
    {
        get => _settings.PostProcessingModelName;
        set => ApplySettingsMutation(s => UpdateActivePostProcessingPreset(s, p => p with { PostProcessingModelName = value ?? string.Empty }));
    }

    public string PostProcessingApiKey
    {
        get => _settings.PostProcessingApiKey;
        set => ApplySettingsMutation(s => UpdateActivePostProcessingPreset(s, p => p with { PostProcessingApiKey = value ?? string.Empty }));
    }

    public string PostProcessingPrompt
    {
        get => _settings.PostProcessingPrompt;
        set => ApplySettingsMutation(s => UpdateActivePostProcessingPreset(s, p => p with { PostProcessingPrompt = value ?? string.Empty }));
    }

    public bool DatasetSavingEnabled
    {
        get => _settings.DatasetSavingEnabled;
        set => ApplySettingsMutation(s => UpdateActivePostProcessingPreset(s, p => p with { DatasetSavingEnabled = value }));
    }

    public string DatasetFilePath
    {
        get => _settings.DatasetFilePath;
        set => ApplySettingsMutation(s => UpdateActivePostProcessingPreset(s, p => p with { DatasetFilePath = value ?? string.Empty }));
    }

    public int RecordingTimeoutMinutes
    {
        get => _settings.RecordingTimeoutMinutes;
        set => ApplySettingsMutation(s => s with { RecordingTimeoutMinutes = value });
    }

    public int TranscribingTimeoutMinutes
    {
        get => _settings.TranscribingTimeoutMinutes;
        set => ApplySettingsMutation(s => s with { TranscribingTimeoutMinutes = value });
    }

    public int PostProcessingTimeoutMinutes
    {
        get => _settings.PostProcessingTimeoutMinutes;
        set => ApplySettingsMutation(s => s with { PostProcessingTimeoutMinutes = value });
    }

    public bool CompletionHookEnabled
    {
        get => _settings.CompletionHookEnabled;
        set => ApplySettingsMutation(s => s with { CompletionHookEnabled = value });
    }

    public string CompletionHookCommand
    {
        get => _settings.CompletionHookCommand;
        set => ApplySettingsMutation(s => s with { CompletionHookCommand = value ?? string.Empty });
    }

    public bool GlobalHotkeyEnabled
    {
        get => _settings.GlobalHotkeyEnabled;
        set => ApplySettingsMutation(s => s with { GlobalHotkeyEnabled = value });
    }

    public string GlobalHotkey
    {
        get => _settings.GlobalHotkey;
        set => ApplySettingsMutation(s => s with { GlobalHotkey = value ?? string.Empty });
    }

    public int LogBufferCapacity
    {
        get => _settings.LogBufferCapacity;
        set => ApplySettingsMutation(s => s with { LogBufferCapacity = value });
    }

    public static string SanitizePresetName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(rawName.Length, MaxPresetNameLength));
        var previousWasSpace = true; // Trim leading whitespace

        foreach (var ch in rawName)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                builder.Append(ch);
                previousWasSpace = false;
            }
        }

        var result = builder.ToString().TrimEnd();
        if (result.Length > MaxPresetNameLength)
        {
            result = result[..MaxPresetNameLength].TrimEnd();
        }

        return result;
    }

    public bool SelectConnectionPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        return ApplySettingsMutation(s =>
        {
            var index = FindPresetIndex(s.ConnectionPresets, presetId);
            if (index < 0 || string.Equals(s.ActiveConnectionPresetId, presetId, StringComparison.Ordinal))
            {
                return (s, false);
            }

            var preset = s.ConnectionPresets[index];
            return (ApplyConnectionPresetToSettings(s, s.ConnectionPresets, preset), true);
        });
    }

    public ConnectionPreset CreateConnectionPreset(string? name = null)
    {
        return ApplySettingsMutation(s =>
        {
            var sanitized = SanitizePresetName(name);
            var baseName = string.IsNullOrEmpty(sanitized) ? "New Preset" : sanitized;
            var uniqueName = MakeUniquePresetName(baseName, s.ConnectionPresets.Select(p => p.Name));

            var created = new ConnectionPreset
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = uniqueName,
                ServerAddress = "http://localhost:5000",
                ApiKey = string.Empty,
                Model = "whisper-large",
                Language = "en",
                Prompt = string.Empty,
                UseJsonTranscriptionResponse = false
            };

            var updatedList = AppendPreset(s.ConnectionPresets, created);
            return (ApplyConnectionPresetToSettings(s, updatedList, created), created);
        });
    }

    public ConnectionPreset DuplicateActiveConnectionPreset(string? name = null)
    {
        return ApplySettingsMutation(s =>
        {
            var activeIndex = ResolveActiveIndex(s.ConnectionPresets, s.ActiveConnectionPresetId);
            var active = s.ConnectionPresets[activeIndex];
            var newName = ResolveDuplicateName(name, active.Name, s.ConnectionPresets.Select(p => p.Name));

            var duplicate = active with
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = newName
            };

            var updatedList = InsertPresetAt(s.ConnectionPresets, activeIndex + 1, duplicate);
            return (ApplyConnectionPresetToSettings(s, updatedList, duplicate), duplicate);
        });
    }

    public bool RenameConnectionPreset(string presetId, string newName)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        var sanitized = SanitizePresetName(newName);
        if (string.IsNullOrEmpty(sanitized))
        {
            return false;
        }

        return ApplySettingsMutation(s =>
        {
            var index = FindPresetIndex(s.ConnectionPresets, presetId);
            if (index < 0)
            {
                return (s, false);
            }

            if (HasNameCollision(s.ConnectionPresets, presetId, sanitized))
            {
                return (s, false);
            }

            var existing = s.ConnectionPresets[index];
            if (string.Equals(existing.Name, sanitized, StringComparison.Ordinal))
            {
                return (s, true);
            }

            var updatedPreset = existing with { Name = sanitized };
            var updatedList = ReplacePresetAt(s.ConnectionPresets, index, updatedPreset);
            return (s with { ConnectionPresets = updatedList }, true);
        });
    }

    public bool DeleteConnectionPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        return ApplySettingsMutation(s =>
        {
            if (s.ConnectionPresets.Count <= 1)
            {
                return (s, false);
            }

            var removedIndex = FindPresetIndex(s.ConnectionPresets, presetId);
            if (removedIndex < 0)
            {
                return (s, false);
            }

            var updatedList = RemovePresetAt(s.ConnectionPresets, removedIndex);
            if (string.Equals(s.ActiveConnectionPresetId, presetId, StringComparison.Ordinal))
            {
                var nextActive = updatedList[Math.Max(0, removedIndex - 1)];
                return (ApplyConnectionPresetToSettings(s, updatedList, nextActive), true);
            }

            return (s with { ConnectionPresets = updatedList }, true);
        });
    }

    public bool SelectPostProcessingPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        return ApplySettingsMutation(s =>
        {
            var index = FindPresetIndex(s.PostProcessingPresets, presetId);
            if (index < 0 || string.Equals(s.ActivePostProcessingPresetId, presetId, StringComparison.Ordinal))
            {
                return (s, false);
            }

            var preset = s.PostProcessingPresets[index];
            return (ApplyPostProcessingPresetToSettings(s, s.PostProcessingPresets, preset), true);
        });
    }

    public PostProcessingPreset CreatePostProcessingPreset(string? name = null)
    {
        return ApplySettingsMutation(s =>
        {
            var sanitized = SanitizePresetName(name);
            var baseName = string.IsNullOrEmpty(sanitized) ? "New Preset" : sanitized;
            var uniqueName = MakeUniquePresetName(baseName, s.PostProcessingPresets.Select(p => p.Name));

            var created = new PostProcessingPreset
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = uniqueName,
                PostProcessingApiUrl = "http://localhost:11434",
                PostProcessingModelName = "llama3.2",
                PostProcessingApiKey = string.Empty,
                PostProcessingPrompt = "Improve and format the following text:",
                DatasetSavingEnabled = false,
                DatasetFilePath = string.Empty
            };

            var updatedList = AppendPreset(s.PostProcessingPresets, created);
            return (ApplyPostProcessingPresetToSettings(s, updatedList, created), created);
        });
    }

    public PostProcessingPreset DuplicateActivePostProcessingPreset(string? name = null)
    {
        return ApplySettingsMutation(s =>
        {
            var activeIndex = ResolveActiveIndex(s.PostProcessingPresets, s.ActivePostProcessingPresetId);
            var active = s.PostProcessingPresets[activeIndex];
            var newName = ResolveDuplicateName(name, active.Name, s.PostProcessingPresets.Select(p => p.Name));

            var duplicate = active with
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = newName
            };

            var updatedList = InsertPresetAt(s.PostProcessingPresets, activeIndex + 1, duplicate);
            return (ApplyPostProcessingPresetToSettings(s, updatedList, duplicate), duplicate);
        });
    }

    public bool RenamePostProcessingPreset(string presetId, string newName)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        var sanitized = SanitizePresetName(newName);
        if (string.IsNullOrEmpty(sanitized))
        {
            return false;
        }

        return ApplySettingsMutation(s =>
        {
            var index = FindPresetIndex(s.PostProcessingPresets, presetId);
            if (index < 0)
            {
                return (s, false);
            }

            if (HasNameCollision(s.PostProcessingPresets, presetId, sanitized))
            {
                return (s, false);
            }

            var existing = s.PostProcessingPresets[index];
            if (string.Equals(existing.Name, sanitized, StringComparison.Ordinal))
            {
                return (s, true);
            }

            var updatedPreset = existing with { Name = sanitized };
            var updatedList = ReplacePresetAt(s.PostProcessingPresets, index, updatedPreset);
            return (s with { PostProcessingPresets = updatedList }, true);
        });
    }

    public bool DeletePostProcessingPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        return ApplySettingsMutation(s =>
        {
            if (s.PostProcessingPresets.Count <= 1)
            {
                return (s, false);
            }

            var removedIndex = FindPresetIndex(s.PostProcessingPresets, presetId);
            if (removedIndex < 0)
            {
                return (s, false);
            }

            var updatedList = RemovePresetAt(s.PostProcessingPresets, removedIndex);
            if (string.Equals(s.ActivePostProcessingPresetId, presetId, StringComparison.Ordinal))
            {
                var nextActive = updatedList[Math.Max(0, removedIndex - 1)];
                return (ApplyPostProcessingPresetToSettings(s, updatedList, nextActive), true);
            }

            return (s with { PostProcessingPresets = updatedList }, true);
        });
    }

    public Task FlushSaveAsync() => SaveSettingsAsync(_settings);

    // Executes mutation under _updateLock and emits notifications strictly outside the lock.
    private void ApplySettingsMutation(Func<AppSettings, AppSettings> updateFunc)
    {
        AppSettings oldSettings;
        AppSettings newSettings;

        lock (_updateLock)
        {
            oldSettings = _settings;
            newSettings = updateFunc(oldSettings);
            if (newSettings == oldSettings)
            {
                return;
            }

            _settings = newSettings;
        }

        RaiseChangedProperties(oldSettings, newSettings);
        _settingsSubject.OnNext(newSettings);
    }

    private TResult ApplySettingsMutation<TResult>(Func<AppSettings, (AppSettings NewSettings, TResult Result)> updateFunc)
    {
        AppSettings oldSettings;
        AppSettings newSettings;
        TResult result;

        lock (_updateLock)
        {
            oldSettings = _settings;
            (newSettings, result) = updateFunc(oldSettings);
            if (newSettings == oldSettings)
            {
                return result;
            }

            _settings = newSettings;
        }

        RaiseChangedProperties(oldSettings, newSettings);
        _settingsSubject.OnNext(newSettings);
        return result;
    }

    private void RaiseChangedProperties(AppSettings oldSettings, AppSettings newSettings)
    {
        RaiseIfChanged(oldSettings.ServerAddress, newSettings.ServerAddress, nameof(ServerAddress));
        RaiseIfChanged(oldSettings.ApiKey, newSettings.ApiKey, nameof(ApiKey));
        RaiseIfChanged(oldSettings.Model, newSettings.Model, nameof(Model));
        RaiseIfChanged(oldSettings.Language, newSettings.Language, nameof(Language));
        RaiseIfChanged(oldSettings.Prompt, newSettings.Prompt, nameof(Prompt));
        RaiseIfChanged(oldSettings.UseJsonTranscriptionResponse, newSettings.UseJsonTranscriptionResponse, nameof(UseJsonTranscriptionResponse));
        RaiseIfChanged(oldSettings.SaveAudioFile, newSettings.SaveAudioFile, nameof(SaveAudioFile));
        RaiseIfChanged(oldSettings.AudioFilePath, newSettings.AudioFilePath, nameof(AudioFilePath));
        RaiseIfChanged(oldSettings.UseWavFormat, newSettings.UseWavFormat, nameof(UseWavFormat));
        RaiseIfChanged(oldSettings.KeepLastRecording, newSettings.KeepLastRecording, nameof(KeepLastRecording));
        RaiseIfChanged(oldSettings.PreferredCaptureDevice, newSettings.PreferredCaptureDevice, nameof(PreferredCaptureDevice));
        RaiseIfChanged(oldSettings.OutputType, newSettings.OutputType, nameof(OutputType));
        RaiseIfChanged(oldSettings.WaylandImeFallbackType, newSettings.WaylandImeFallbackType, nameof(WaylandImeFallbackType));
        RaiseIfChanged(oldSettings.WaylandImeAlwaysRunFallback, newSettings.WaylandImeAlwaysRunFallback, nameof(WaylandImeAlwaysRunFallback));
        RaiseIfChanged(oldSettings.PostProcessingEnabled, newSettings.PostProcessingEnabled, nameof(PostProcessingEnabled));
        RaiseIfChanged(oldSettings.PostProcessingApiUrl, newSettings.PostProcessingApiUrl, nameof(PostProcessingApiUrl));
        RaiseIfChanged(oldSettings.PostProcessingModelName, newSettings.PostProcessingModelName, nameof(PostProcessingModelName));
        RaiseIfChanged(oldSettings.PostProcessingApiKey, newSettings.PostProcessingApiKey, nameof(PostProcessingApiKey));
        RaiseIfChanged(oldSettings.PostProcessingPrompt, newSettings.PostProcessingPrompt, nameof(PostProcessingPrompt));
        RaiseIfChanged(oldSettings.DatasetSavingEnabled, newSettings.DatasetSavingEnabled, nameof(DatasetSavingEnabled));
        RaiseIfChanged(oldSettings.DatasetFilePath, newSettings.DatasetFilePath, nameof(DatasetFilePath));
        RaiseIfChanged(oldSettings.RecordingTimeoutMinutes, newSettings.RecordingTimeoutMinutes, nameof(RecordingTimeoutMinutes));
        RaiseIfChanged(oldSettings.TranscribingTimeoutMinutes, newSettings.TranscribingTimeoutMinutes, nameof(TranscribingTimeoutMinutes));
        RaiseIfChanged(oldSettings.PostProcessingTimeoutMinutes, newSettings.PostProcessingTimeoutMinutes, nameof(PostProcessingTimeoutMinutes));
        RaiseIfChanged(oldSettings.CompletionHookEnabled, newSettings.CompletionHookEnabled, nameof(CompletionHookEnabled));
        RaiseIfChanged(oldSettings.CompletionHookCommand, newSettings.CompletionHookCommand, nameof(CompletionHookCommand));
        RaiseIfChanged(oldSettings.GlobalHotkeyEnabled, newSettings.GlobalHotkeyEnabled, nameof(GlobalHotkeyEnabled));
        RaiseIfChanged(oldSettings.GlobalHotkey, newSettings.GlobalHotkey, nameof(GlobalHotkey));
        RaiseIfChanged(oldSettings.LogBufferCapacity, newSettings.LogBufferCapacity, nameof(LogBufferCapacity));
        RaiseIfChanged(oldSettings.ConnectionPresets, newSettings.ConnectionPresets, nameof(ConnectionPresets));
        RaiseIfChanged(oldSettings.ActiveConnectionPresetId, newSettings.ActiveConnectionPresetId, nameof(ActiveConnectionPresetId));
        RaiseIfChanged(oldSettings.PostProcessingPresets, newSettings.PostProcessingPresets, nameof(PostProcessingPresets));
        RaiseIfChanged(oldSettings.ActivePostProcessingPresetId, newSettings.ActivePostProcessingPresetId, nameof(ActivePostProcessingPresetId));
    }

    private void RaiseIfChanged<T>(T oldValue, T newValue, string propertyName)
    {
        if (!EqualityComparer<T>.Default.Equals(oldValue, newValue))
        {
            this.RaisePropertyChanged(propertyName);
        }
    }

    private static AppSettings UpdateActiveConnectionPreset(
        AppSettings settings,
        Func<ConnectionPreset, ConnectionPreset> updatePreset)
    {
        var activeIndex = ResolveActiveIndex(settings.ConnectionPresets, settings.ActiveConnectionPresetId);
        var currentPreset = settings.ConnectionPresets[activeIndex];
        var updatedPreset = updatePreset(currentPreset);

        var updatedList = updatedPreset == currentPreset
            ? settings.ConnectionPresets
            : ReplacePresetAt(settings.ConnectionPresets, activeIndex, updatedPreset);

        return ApplyConnectionPresetToSettings(settings, updatedList, updatedPreset);
    }

    private static AppSettings UpdateActivePostProcessingPreset(
        AppSettings settings,
        Func<PostProcessingPreset, PostProcessingPreset> updatePreset)
    {
        var activeIndex = ResolveActiveIndex(settings.PostProcessingPresets, settings.ActivePostProcessingPresetId);
        var currentPreset = settings.PostProcessingPresets[activeIndex];
        var updatedPreset = updatePreset(currentPreset);

        var updatedList = updatedPreset == currentPreset
            ? settings.PostProcessingPresets
            : ReplacePresetAt(settings.PostProcessingPresets, activeIndex, updatedPreset);

        return ApplyPostProcessingPresetToSettings(settings, updatedList, updatedPreset);
    }

    private static AppSettings ApplyConnectionPresetToSettings(
        AppSettings settings,
        EquatableList<ConnectionPreset> presets,
        ConnectionPreset activePreset)
    {
        return settings with
        {
            ConnectionPresets = presets,
            ActiveConnectionPresetId = activePreset.Id,
            ServerAddress = activePreset.ServerAddress,
            ApiKey = activePreset.ApiKey,
            Model = activePreset.Model,
            Language = activePreset.Language,
            Prompt = activePreset.Prompt,
            UseJsonTranscriptionResponse = activePreset.UseJsonTranscriptionResponse
        };
    }

    private static AppSettings ApplyPostProcessingPresetToSettings(
        AppSettings settings,
        EquatableList<PostProcessingPreset> presets,
        PostProcessingPreset activePreset)
    {
        return settings with
        {
            PostProcessingPresets = presets,
            ActivePostProcessingPresetId = activePreset.Id,
            PostProcessingApiUrl = activePreset.PostProcessingApiUrl,
            PostProcessingModelName = activePreset.PostProcessingModelName,
            PostProcessingApiKey = activePreset.PostProcessingApiKey,
            PostProcessingPrompt = activePreset.PostProcessingPrompt,
            DatasetSavingEnabled = activePreset.DatasetSavingEnabled,
            DatasetFilePath = activePreset.DatasetFilePath
        };
    }

    private AppSettings NormalizePresets(AppSettings raw)
    {
        var coalesced = raw with
        {
            ServerAddress = raw.ServerAddress ?? string.Empty,
            ApiKey = raw.ApiKey ?? string.Empty,
            Model = raw.Model ?? string.Empty,
            Language = raw.Language ?? string.Empty,
            Prompt = raw.Prompt ?? string.Empty,
            AudioFilePath = raw.AudioFilePath ?? string.Empty,
            PreferredCaptureDevice = raw.PreferredCaptureDevice ?? string.Empty,
            PostProcessingApiUrl = raw.PostProcessingApiUrl ?? string.Empty,
            PostProcessingModelName = raw.PostProcessingModelName ?? string.Empty,
            PostProcessingApiKey = raw.PostProcessingApiKey ?? string.Empty,
            PostProcessingPrompt = raw.PostProcessingPrompt ?? string.Empty,
            DatasetFilePath = raw.DatasetFilePath ?? string.Empty,
            CompletionHookCommand = raw.CompletionHookCommand ?? string.Empty,
            GlobalHotkey = raw.GlobalHotkey ?? string.Empty,
            ActiveConnectionPresetId = raw.ActiveConnectionPresetId ?? string.Empty,
            ActivePostProcessingPresetId = raw.ActivePostProcessingPresetId ?? string.Empty
        };

        // Normalize Connection Presets
        EquatableList<ConnectionPreset> normalizedConnections;
        ConnectionPreset activeConnection;
        if (raw.ConnectionPresets is null || raw.ConnectionPresets.Count == 0)
        {
            activeConnection = new ConnectionPreset
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = "Default",
                ServerAddress = coalesced.ServerAddress,
                ApiKey = coalesced.ApiKey,
                Model = coalesced.Model,
                Language = coalesced.Language,
                Prompt = coalesced.Prompt,
                UseJsonTranscriptionResponse = coalesced.UseJsonTranscriptionResponse
            };
            normalizedConnections = new EquatableList<ConnectionPreset>(new[] { activeConnection });
        }
        else
        {
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<ConnectionPreset>(raw.ConnectionPresets.Count);

            foreach (var preset in raw.ConnectionPresets)
            {
                if (preset is null)
                {
                    continue;
                }

                var id = ResolveUniqueId(preset.Id, seenIds);
                var sanitizedName = SanitizePresetName(preset.Name);
                var baseName = string.IsNullOrEmpty(sanitizedName) ? "Preset" : sanitizedName;
                var uniqueName = MakeUniquePresetName(baseName, seenNames);

                list.Add(preset with
                {
                    Id = id,
                    Name = uniqueName,
                    ServerAddress = preset.ServerAddress ?? string.Empty,
                    ApiKey = preset.ApiKey ?? string.Empty,
                    Model = preset.Model ?? string.Empty,
                    Language = preset.Language ?? string.Empty,
                    Prompt = preset.Prompt ?? string.Empty
                });
            }

            if (list.Count == 0)
            {
                activeConnection = new ConnectionPreset
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = "Default",
                    ServerAddress = coalesced.ServerAddress,
                    ApiKey = coalesced.ApiKey,
                    Model = coalesced.Model,
                    Language = coalesced.Language,
                    Prompt = coalesced.Prompt,
                    UseJsonTranscriptionResponse = coalesced.UseJsonTranscriptionResponse
                };
                list.Add(activeConnection);
            }
            else
            {
                var activeIndex = ResolveActiveIndex(list, coalesced.ActiveConnectionPresetId);
                activeConnection = list[activeIndex];

                if (coalesced.ServerAddress != activeConnection.ServerAddress ||
                    coalesced.ApiKey != activeConnection.ApiKey ||
                    coalesced.Model != activeConnection.Model ||
                    coalesced.Language != activeConnection.Language ||
                    coalesced.Prompt != activeConnection.Prompt ||
                    coalesced.UseJsonTranscriptionResponse != activeConnection.UseJsonTranscriptionResponse)
                {
                    _logger.Warning(
                        "Flat connection settings differed from active preset {PresetName} ({PresetId}); synchronizing flat fields from active preset",
                        activeConnection.Name,
                        activeConnection.Id);
                }
            }

            normalizedConnections = new EquatableList<ConnectionPreset>(list);
        }

        // Normalize Post-Processing Presets
        EquatableList<PostProcessingPreset> normalizedPostProcessing;
        PostProcessingPreset activePostProcessing;
        if (raw.PostProcessingPresets is null || raw.PostProcessingPresets.Count == 0)
        {
            activePostProcessing = new PostProcessingPreset
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = "Default",
                PostProcessingApiUrl = coalesced.PostProcessingApiUrl,
                PostProcessingModelName = coalesced.PostProcessingModelName,
                PostProcessingApiKey = coalesced.PostProcessingApiKey,
                PostProcessingPrompt = coalesced.PostProcessingPrompt,
                DatasetSavingEnabled = coalesced.DatasetSavingEnabled,
                DatasetFilePath = coalesced.DatasetFilePath
            };
            normalizedPostProcessing = new EquatableList<PostProcessingPreset>(new[] { activePostProcessing });
        }
        else
        {
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<PostProcessingPreset>(raw.PostProcessingPresets.Count);

            foreach (var preset in raw.PostProcessingPresets)
            {
                if (preset is null)
                {
                    continue;
                }

                var id = ResolveUniqueId(preset.Id, seenIds);
                var sanitizedName = SanitizePresetName(preset.Name);
                var baseName = string.IsNullOrEmpty(sanitizedName) ? "Preset" : sanitizedName;
                var uniqueName = MakeUniquePresetName(baseName, seenNames);

                list.Add(preset with
                {
                    Id = id,
                    Name = uniqueName,
                    PostProcessingApiUrl = preset.PostProcessingApiUrl ?? string.Empty,
                    PostProcessingModelName = preset.PostProcessingModelName ?? string.Empty,
                    PostProcessingApiKey = preset.PostProcessingApiKey ?? string.Empty,
                    PostProcessingPrompt = preset.PostProcessingPrompt ?? string.Empty,
                    DatasetFilePath = preset.DatasetFilePath ?? string.Empty
                });
            }

            if (list.Count == 0)
            {
                activePostProcessing = new PostProcessingPreset
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = "Default",
                    PostProcessingApiUrl = coalesced.PostProcessingApiUrl,
                    PostProcessingModelName = coalesced.PostProcessingModelName,
                    PostProcessingApiKey = coalesced.PostProcessingApiKey,
                    PostProcessingPrompt = coalesced.PostProcessingPrompt,
                    DatasetSavingEnabled = coalesced.DatasetSavingEnabled,
                    DatasetFilePath = coalesced.DatasetFilePath
                };
                list.Add(activePostProcessing);
            }
            else
            {
                var activeIndex = ResolveActiveIndex(list, coalesced.ActivePostProcessingPresetId);
                activePostProcessing = list[activeIndex];

                if (coalesced.PostProcessingApiUrl != activePostProcessing.PostProcessingApiUrl ||
                    coalesced.PostProcessingModelName != activePostProcessing.PostProcessingModelName ||
                    coalesced.PostProcessingApiKey != activePostProcessing.PostProcessingApiKey ||
                    coalesced.PostProcessingPrompt != activePostProcessing.PostProcessingPrompt ||
                    coalesced.DatasetSavingEnabled != activePostProcessing.DatasetSavingEnabled ||
                    coalesced.DatasetFilePath != activePostProcessing.DatasetFilePath)
                {
                    _logger.Warning(
                        "Flat post-processing settings differed from active preset {PresetName} ({PresetId}); synchronizing flat fields from active preset",
                        activePostProcessing.Name,
                        activePostProcessing.Id);
                }
            }

            normalizedPostProcessing = new EquatableList<PostProcessingPreset>(list);
        }

        var result = ApplyConnectionPresetToSettings(coalesced, normalizedConnections, activeConnection);
        return ApplyPostProcessingPresetToSettings(result, normalizedPostProcessing, activePostProcessing);
    }

    private static string ResolveUniqueId(string? rawId, HashSet<string> seenIds)
    {
        var id = string.IsNullOrWhiteSpace(rawId) ? Guid.NewGuid().ToString("N") : rawId.Trim();
        while (!seenIds.Add(id))
        {
            id = Guid.NewGuid().ToString("N");
        }

        return id;
    }

    private static string MakeUniquePresetName(string baseName, IEnumerable<string> existingNames)
    {
        var usedNames = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        return MakeUniquePresetName(baseName, usedNames);
    }

    private static string MakeUniquePresetName(string baseName, HashSet<string> usedNames)
    {
        var clampedBase = baseName.Length > MaxPresetNameLength
            ? baseName[..MaxPresetNameLength].TrimEnd()
            : baseName;

        if (string.IsNullOrEmpty(clampedBase))
        {
            clampedBase = "Preset";
        }

        if (usedNames.Add(clampedBase))
        {
            return clampedBase;
        }

        for (var index = 2; ; index++)
        {
            var suffix = $" {index}";
            var maxStemLength = MaxPresetNameLength - suffix.Length;
            var stem = clampedBase.Length > maxStemLength
                ? clampedBase[..maxStemLength].TrimEnd()
                : clampedBase;

            var candidate = stem + suffix;
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string ResolveDuplicateName(string? explicitName, string activeName, IEnumerable<string> existingNames)
    {
        var sanitized = SanitizePresetName(explicitName);
        if (!string.IsNullOrEmpty(sanitized))
        {
            return MakeUniquePresetName(sanitized, existingNames);
        }

        var stem = StripCopySuffix(activeName);
        var usedNames = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);

        const string firstSuffix = " (Copy)";
        var firstMaxStem = MaxPresetNameLength - firstSuffix.Length;
        var firstStem = stem.Length > firstMaxStem ? stem[..firstMaxStem].TrimEnd() : stem;
        var firstCandidate = firstStem + firstSuffix;
        if (usedNames.Add(firstCandidate))
        {
            return firstCandidate;
        }

        for (var index = 2; ; index++)
        {
            var suffix = $" (Copy {index})";
            var maxStem = MaxPresetNameLength - suffix.Length;
            var truncatedStem = stem.Length > maxStem ? stem[..maxStem].TrimEnd() : stem;
            var candidate = truncatedStem + suffix;
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string StripCopySuffix(string name)
    {
        var stem = name.TrimEnd();
        const string exactSuffix = " (Copy)";
        const string numberedPrefix = " (Copy ";

        while (true)
        {
            if (stem.EndsWith(exactSuffix, StringComparison.OrdinalIgnoreCase))
            {
                stem = stem[..^exactSuffix.Length].TrimEnd();
                continue;
            }

            if (stem.EndsWith(')'))
            {
                var openIndex = stem.LastIndexOf(numberedPrefix, StringComparison.OrdinalIgnoreCase);
                if (openIndex >= 0)
                {
                    var numberSpan = stem.AsSpan(
                        openIndex + numberedPrefix.Length,
                        stem.Length - openIndex - numberedPrefix.Length - 1);

                    if (int.TryParse(numberSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var copyNumber) &&
                        copyNumber > 0)
                    {
                        stem = stem[..openIndex].TrimEnd();
                        continue;
                    }
                }
            }

            break;
        }

        return string.IsNullOrEmpty(stem) ? "Preset" : stem;
    }

    private static int FindPresetIndex<T>(IReadOnlyList<T> presets, string? id) where T : IPresetItem
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return -1;
        }

        for (var i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].Id, id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static int ResolveActiveIndex<T>(IReadOnlyList<T> presets, string? activeId) where T : IPresetItem
    {
        var index = FindPresetIndex(presets, activeId);
        return index >= 0 ? index : 0;
    }

    private static bool HasNameCollision<T>(IReadOnlyList<T> presets, string excludeId, string candidateName)
        where T : IPresetItem
    {
        for (var i = 0; i < presets.Count; i++)
        {
            var preset = presets[i];
            if (!string.Equals(preset.Id, excludeId, StringComparison.Ordinal) &&
                string.Equals(preset.Name, candidateName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static EquatableList<T> AppendPreset<T>(IReadOnlyList<T> presets, T item)
    {
        var array = new T[presets.Count + 1];
        for (var i = 0; i < presets.Count; i++)
        {
            array[i] = presets[i];
        }
        array[presets.Count] = item;
        return new EquatableList<T>(array);
    }

    private static EquatableList<T> InsertPresetAt<T>(IReadOnlyList<T> presets, int index, T item)
    {
        var clampedIndex = Math.Clamp(index, 0, presets.Count);
        var array = new T[presets.Count + 1];
        for (var i = 0; i < clampedIndex; i++)
        {
            array[i] = presets[i];
        }
        array[clampedIndex] = item;
        for (var i = clampedIndex; i < presets.Count; i++)
        {
            array[i + 1] = presets[i];
        }
        return new EquatableList<T>(array);
    }

    private static EquatableList<T> ReplacePresetAt<T>(IReadOnlyList<T> presets, int index, T item)
    {
        var array = new T[presets.Count];
        for (var i = 0; i < presets.Count; i++)
        {
            array[i] = i == index ? item : presets[i];
        }
        return new EquatableList<T>(array);
    }

    private static EquatableList<T> RemovePresetAt<T>(IReadOnlyList<T> presets, int index)
    {
        var array = new T[presets.Count - 1];
        var target = 0;
        for (var i = 0; i < presets.Count; i++)
        {
            if (i != index)
            {
                array[target++] = presets[i];
            }
        }
        return new EquatableList<T>(array);
    }

    // Get the path to the settings file
    private string GetSettingsPath()
    {
        if (!string.IsNullOrWhiteSpace(_settingsFilePath))
        {
            return _settingsFilePath;
        }

        try
        {
            var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var configDir = Path.Combine(appDataPath, "WhisperVoiceInput");

            if (!Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
                _logger.Information("Created configuration directory: {Path}", configDir);
            }

            return Path.Combine(configDir, "settings.json");
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to create configuration directory, using local path");
            return "settings.json";
        }
    }

    private void TryBackupLegacySettings(string path)
    {
        var backupPath = $"{path}.pre-presets.bak";
        try
        {
            if (!File.Exists(backupPath))
            {
                File.Copy(path, backupPath, overwrite: false);
                _logger.Information("Backed up legacy settings before preset migration to {BackupPath}", backupPath);
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Failed to back up legacy settings from {Path} to {BackupPath}", path, backupPath);
        }
    }

    private void TryBackupCorruptSettings(string path)
    {
        var backupPath = $"{path}.bak";
        try
        {
            if (File.Exists(path))
            {
                File.Copy(path, backupPath, overwrite: true);
                _logger.Warning("Backed up corrupt settings file from {Path} to {BackupPath}", path, backupPath);
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to back up corrupt settings file from {Path} to {BackupPath}", path, backupPath);
        }
    }

    private void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Failed to delete temporary settings file {TempPath}", tempPath);
        }
    }

    // Load settings from disk
    private void LoadSettings()
    {
        try
        {
            var path = GetSettingsPath();
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                AppSettings? deserialized;
                try
                {
                    deserialized = JsonSerializer.Deserialize<AppSettings>(json);
                }
                catch (JsonException ex)
                {
                    _logger.Error(ex, "Failed to parse settings JSON at {Path}, backing up and using default values", path);
                    TryBackupCorruptSettings(path);
                    return;
                }

                if (deserialized is null)
                {
                    _logger.Warning("Settings JSON at {Path} deserialized to null, backing up and using default values", path);
                    TryBackupCorruptSettings(path);
                    return;
                }

                if (deserialized.ConnectionPresets is null || deserialized.ConnectionPresets.Count == 0 ||
                    deserialized.PostProcessingPresets is null || deserialized.PostProcessingPresets.Count == 0)
                {
                    TryBackupLegacySettings(path);
                }

                var normalized = NormalizePresets(deserialized);
                var requiresMigrationSave = normalized != deserialized;

                AppSettings oldSettings;
                lock (_updateLock)
                {
                    oldSettings = _settings;
                    _settings = normalized;
                    _lastSavedSettings = requiresMigrationSave ? deserialized : normalized;
                }

                RaiseChangedProperties(oldSettings, normalized);
                _settingsSubject.OnNext(normalized);

                _logger.Information("Settings loaded successfully from {Path}", path);

                if (requiresMigrationSave)
                {
                    _logger.Information("Persisting normalized/migrated preset settings to {Path}", path);
                    _ = SaveSettingsAsync(normalized);
                }

                return;
            }

            _logger.Information("Settings file not found, using default values");
            _ = SaveSettingsAsync(_settings);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to load settings, using default values");
        }
    }

    // Save settings to disk with concurrency protection and duplicate prevention
    private async Task SaveSettingsAsync(AppSettings settingsToSave)
    {
        // Quick check to avoid unnecessary saves
        if (settingsToSave == _lastSavedSettings)
        {
            _logger.Debug("Settings unchanged, skipping save");
            return;
        }

        if (!await _saveSemaphore.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
        {
            _logger.Warning("Failed to acquire save semaphore within timeout");
            return;
        }

        try
        {
            // Double-check after acquiring semaphore
            if (settingsToSave == _lastSavedSettings)
            {
                _logger.Debug("Settings unchanged after acquiring semaphore, skipping save");
                return;
            }

            var json = JsonSerializer.Serialize(settingsToSave, SaveJsonOptions);

            var path = GetSettingsPath();
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Atomic write using sibling temp file in the same directory
            var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(tempPath, json).ConfigureAwait(false);
                if (!OperatingSystem.IsWindows())
                {
                    var unixMode = File.Exists(path)
                        ? File.GetUnixFileMode(path)
                        : UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    File.SetUnixFileMode(tempPath, unixMode);
                }
                File.Move(tempPath, path, overwrite: true);
                _lastSavedSettings = settingsToSave;
                _logger.Debug("Settings saved successfully to {Path}", path);
                return;
            }
            catch (Exception ex)
            {
                TryDeleteTempFile(tempPath);
                _logger.Warning(ex, "Atomic temp-file save failed for {Path}, falling back to direct write", path);
            }

            await File.WriteAllTextAsync(path, json).ConfigureAwait(false);
            _lastSavedSettings = settingsToSave;
            _logger.Debug("Settings saved successfully to {Path} via direct write", path);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to save settings");
        }
        finally
        {
            _saveSemaphore.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _saveSubscription.Dispose();

        if (_settings != _lastSavedSettings)
        {
            try
            {
                Task.Run(FlushSaveAsync).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Failed to flush settings during disposal");
            }
        }

        _settingsSubject.Dispose();
        _saveSemaphore.Dispose();
    }
}
