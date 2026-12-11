using System;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ReactiveUI.Avalonia;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using ReactiveUI.Validation.Extensions;
using ReactiveUI.Validation.Helpers;
using ReactiveUI.Validation.States;
using Serilog;
using WhisperVoiceInput.Models;
using WhisperVoiceInput.Services;

namespace WhisperVoiceInput.ViewModels;

public partial class MainWindowViewModel : ReactiveValidationObject
{
    private readonly ILogger _logger;
    private readonly SettingsService _settingsService;
    private readonly SoundFlowAudioService? _audioService;
    private readonly CompositeDisposable _subscriptions = new();
    private bool _isApplyingSettings;
    private const string DefaultDeviceLabel = "System default";
    private const string UnavailableSuffix = " (Unavailable)";

    public static ResultOutputType[] WaylandImeFallbackChoices { get; } =
        Enum.GetValues<ResultOutputType>()
            .Where(v => v != ResultOutputType.WaylandInputMethod)
            .ToArray();

    // Two-way bindable input properties for UI using source generation
    [Reactive] public partial string ServerAddressInput { get; set; } = string.Empty;
    [Reactive] public partial string ApiKeyInput { get; set; } = string.Empty;
    [Reactive] public partial string ModelInput { get; set; } = string.Empty;
    [Reactive] public partial string LanguageInput { get; set; } = string.Empty;
    [Reactive] public partial string PromptInput { get; set; } = string.Empty;
    [Reactive] public partial bool UseJsonTranscriptionResponseInput { get; set; }
    [Reactive] public partial bool SaveAudioFileInput { get; set; }
    [Reactive] public partial string AudioFilePathInput { get; set; } = string.Empty;
    [Reactive] public partial bool UseWavFormatInput { get; set; }
    [Reactive] public partial bool KeepLastRecordingInput { get; set; }
    [Reactive] public partial string PreferredCaptureDeviceInput { get; set; } = string.Empty;
    [Reactive] public partial string SelectedCaptureDeviceItem { get; set; } = DefaultDeviceLabel;
    [Reactive] public partial string[] AvailableCaptureDevices { get; set; } = Array.Empty<string>();
    [Reactive] public partial ResultOutputType OutputTypeInput { get; set; }
    [Reactive] public partial ResultOutputType WaylandImeFallbackTypeInput { get; set; }
    [Reactive] public partial bool IsWaylandImeSelected { get; set; }
    [Reactive] public partial bool WaylandImeAlwaysRunFallbackInput { get; set; }
    [Reactive] public partial bool PostProcessingEnabledInput { get; set; }
    [Reactive] public partial string PostProcessingApiUrlInput { get; set; } = string.Empty;
    [Reactive] public partial string PostProcessingModelNameInput { get; set; } = string.Empty;
    [Reactive] public partial string PostProcessingApiKeyInput { get; set; } = string.Empty;
    [Reactive] public partial string PostProcessingPromptInput { get; set; } = string.Empty;
    [Reactive] public partial bool DatasetSavingEnabledInput { get; set; }
    [Reactive] public partial string DatasetFilePathInput { get; set; } = string.Empty;
	[Reactive] public partial int RecordingTimeoutMinutesInput { get; set; }
	[Reactive] public partial int TranscribingTimeoutMinutesInput { get; set; }
	[Reactive] public partial int PostProcessingTimeoutMinutesInput { get; set; }
	[Reactive] public partial bool RecordingTimeoutEnabledInput { get; set; }
	[Reactive] public partial bool TranscribingTimeoutEnabledInput { get; set; }
	[Reactive] public partial bool PostProcessingTimeoutEnabledInput { get; set; }
    [Reactive] public partial bool CompletionHookEnabledInput { get; set; }
    [Reactive] public partial string CompletionHookCommandInput { get; set; } = string.Empty;
    [Reactive] public partial bool GlobalHotkeyEnabledInput { get; set; }
    [Reactive] public partial string GlobalHotkeyInput { get; set; } = string.Empty;
    
    public PresetBarViewModel ConnectionPresetBar { get; }
    public PresetBarViewModel PostProcessingPresetBar { get; }

    public ReactiveCommand<Unit, Unit> SelectFolderCommand { get; }
    public ReactiveCommand<Unit, Unit> SelectDatasetFileCommand { get; }
    public ReactiveCommand<Unit, Unit> RefreshCaptureDevicesCommand { get; }
    public ReactiveCommand<Unit, Unit> ClearGlobalHotkeyCommand { get; }

#pragma warning disable CS8618, CS9264
    public MainWindowViewModel() // For design-time data context
    {
        ConnectionPresetBar = PresetBarViewModel.CreateDesignTime();
        PostProcessingPresetBar = PresetBarViewModel.CreateDesignTime();
    }
#pragma warning restore CS8618, CS9264
    
    public MainWindowViewModel(ILogger logger, SettingsService settingsService, SoundFlowAudioService? audioService = null)
    {
        _logger = logger.ForContext<MainWindowViewModel>();
        _settingsService = settingsService;
        _audioService = audioService;

        var settingsChanged = _settingsService.Settings.Select(_ => Unit.Default);

        ConnectionPresetBar = new PresetBarViewModel(
            () =>
            {
                var current = _settingsService.CurrentSettings;
                var items = current.ConnectionPresets
                    .Select(p => new PresetOption(p.Id, p.Name))
                    .ToArray();
                return (items, current.ActiveConnectionPresetId);
            },
            settingsChanged,
            id => _settingsService.SelectConnectionPreset(id),
            () =>
            {
                var created = _settingsService.CreateConnectionPreset();
                return new PresetOption(created.Id, created.Name);
            },
            () =>
            {
                var created = _settingsService.DuplicateActiveConnectionPreset();
                return new PresetOption(created.Id, created.Name);
            },
            (id, name) => _settingsService.RenameConnectionPreset(id, name),
            id => _settingsService.DeleteConnectionPreset(id));

        PostProcessingPresetBar = new PresetBarViewModel(
            () =>
            {
                var current = _settingsService.CurrentSettings;
                var items = current.PostProcessingPresets
                    .Select(p => new PresetOption(p.Id, p.Name))
                    .ToArray();
                return (items, current.ActivePostProcessingPresetId);
            },
            settingsChanged,
            id => _settingsService.SelectPostProcessingPreset(id),
            () =>
            {
                var created = _settingsService.CreatePostProcessingPreset();
                return new PresetOption(created.Id, created.Name);
            },
            () =>
            {
                var created = _settingsService.DuplicateActivePostProcessingPreset();
                return new PresetOption(created.Id, created.Name);
            },
            (id, name) => _settingsService.RenamePostProcessingPreset(id, name),
            id => _settingsService.DeletePostProcessingPreset(id));
        
        // Initialize input properties with current settings values
        ServerAddressInput = _settingsService.ServerAddress;
        ApiKeyInput = _settingsService.ApiKey;
        ModelInput = _settingsService.Model;
        LanguageInput = _settingsService.Language;
        PromptInput = _settingsService.Prompt;
        UseJsonTranscriptionResponseInput = _settingsService.UseJsonTranscriptionResponse;
        SaveAudioFileInput = _settingsService.SaveAudioFile;
        AudioFilePathInput = _settingsService.AudioFilePath;
        UseWavFormatInput = _settingsService.UseWavFormat;
        KeepLastRecordingInput = _settingsService.KeepLastRecording;
        PreferredCaptureDeviceInput = _settingsService.PreferredCaptureDevice;
        OutputTypeInput = _settingsService.OutputType;
        WaylandImeFallbackTypeInput = _settingsService.WaylandImeFallbackType;
        IsWaylandImeSelected = _settingsService.OutputType == ResultOutputType.WaylandInputMethod;
        WaylandImeAlwaysRunFallbackInput = _settingsService.WaylandImeAlwaysRunFallback;
        PostProcessingEnabledInput = _settingsService.PostProcessingEnabled;
        PostProcessingApiUrlInput = _settingsService.PostProcessingApiUrl;
        PostProcessingModelNameInput = _settingsService.PostProcessingModelName;
        PostProcessingApiKeyInput = _settingsService.PostProcessingApiKey;
        PostProcessingPromptInput = _settingsService.PostProcessingPrompt;
		// New dataset saving
        DatasetFilePathInput = _settingsService.DatasetFilePath;
        DatasetSavingEnabledInput = _settingsService.DatasetSavingEnabled;
		// Timeouts (minutes; <=0 disabled)
		RecordingTimeoutMinutesInput = _settingsService.RecordingTimeoutMinutes > 0 ? _settingsService.RecordingTimeoutMinutes : 1;
		TranscribingTimeoutMinutesInput = _settingsService.TranscribingTimeoutMinutes > 0 ? _settingsService.TranscribingTimeoutMinutes : 1;
		PostProcessingTimeoutMinutesInput = _settingsService.PostProcessingTimeoutMinutes > 0 ? _settingsService.PostProcessingTimeoutMinutes : 1;
		RecordingTimeoutEnabledInput = _settingsService.RecordingTimeoutMinutes > 0;
		TranscribingTimeoutEnabledInput = _settingsService.TranscribingTimeoutMinutes > 0;
		PostProcessingTimeoutEnabledInput = _settingsService.PostProcessingTimeoutMinutes > 0;
        CompletionHookEnabledInput = _settingsService.CompletionHookEnabled;
        CompletionHookCommandInput = _settingsService.CompletionHookCommand;
        GlobalHotkeyEnabledInput = _settingsService.GlobalHotkeyEnabled;
        GlobalHotkeyInput = _settingsService.GlobalHotkey;
        
		SetupValidationRules();
		// Initialize capture device list BEFORE wiring Selected->Preferred mapping
		InitializeCaptureDeviceListSkeleton();
		// Now wire up reactive synchronization
		SetupSettingsSynchronization();
        
        // Set up folder selection command
        SelectFolderCommand = ReactiveCommand.CreateFromTask(
            SelectFolderAsync,
            this.WhenAnyValue(x => x.SaveAudioFileInput),
            AvaloniaScheduler.Instance);

        // Select dataset file command
        SelectDatasetFileCommand = ReactiveCommand.CreateFromTask(
            SelectDatasetFileAsync,
            this.WhenAnyValue(x => x.DatasetSavingEnabledInput),
            AvaloniaScheduler.Instance);

        // Refresh capture devices on demand
        RefreshCaptureDevicesCommand = ReactiveCommand.CreateFromTask(
            RefreshCaptureDevicesAsync,
            outputScheduler: AvaloniaScheduler.Instance);

        // Clear global hotkey
        ClearGlobalHotkeyCommand = ReactiveCommand.Create(() =>
        {
            GlobalHotkeyInput = string.Empty;
        }, outputScheduler: AvaloniaScheduler.Instance);
    }

    private void SetupValidationRules()
    {
        // Basic required field validations
        this.ValidationRule(
            vm => vm.ServerAddressInput,
            this.WhenAnyValue(x => x.ServerAddressInput, addr => !string.IsNullOrWhiteSpace(addr)),
            "Server address is required");
            
        this.ValidationRule(
            vm => vm.ModelInput,
            this.WhenAnyValue(x => x.ModelInput, model => !string.IsNullOrWhiteSpace(model)),
            "Model is required");
        
        // Conditional validation for audio file path - only validate when save is enabled
        var audioPathValidation = this.WhenAnyValue(
                x => x.SaveAudioFileInput,
                x => x.AudioFilePathInput,
                (saveEnabled, path) => new { SaveEnabled = saveEnabled, Path = path })
            .Select(state => 
            {
                // Only validate if save audio file is enabled
                if (!state.SaveEnabled)
                    return ValidationState.Valid;

                // Validate directory path when save is enabled
                if (string.IsNullOrWhiteSpace(state.Path))
                    return new ValidationState(false, "Directory path is required when audio saving is enabled");

                if (!Directory.Exists(state.Path))
                    return new ValidationState(false, "Directory does not exist");

                // Check write permissions
                try
                {
                    var testFilePath = Path.Combine(state.Path, $"test_{Guid.NewGuid()}.tmp");
                    using var _ = File.Create(testFilePath, 1, FileOptions.DeleteOnClose);
                }
                catch (UnauthorizedAccessException)
                {
                    return new ValidationState(false, "You don't have permission to write to this directory");
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Error validating path: {Path}", state.Path);
                    return new ValidationState(false, $"Error validating path: {ex.Message}");
                }

                return ValidationState.Valid;
            });

        this.ValidationRule(vm => vm.AudioFilePathInput, audioPathValidation);
        
        // Conditional validation for post-processing API URL - only validate when post-processing is enabled
        var postProcessingApiUrlValidation = this.WhenAnyValue(
                x => x.PostProcessingEnabledInput,
                x => x.PostProcessingApiUrlInput,
                (enabled, apiUrl) => !enabled || !string.IsNullOrWhiteSpace(apiUrl));

        this.ValidationRule(
            vm => vm.PostProcessingApiUrlInput,
            postProcessingApiUrlValidation,
            "API URL is required when post-processing is enabled");
        
        // Conditional validation for post-processing model name
        var postProcessingModelValidation = this.WhenAnyValue(
                x => x.PostProcessingEnabledInput,
                x => x.PostProcessingModelNameInput,
                (enabled, modelName) => !enabled || !string.IsNullOrWhiteSpace(modelName));

        this.ValidationRule(
            vm => vm.PostProcessingModelNameInput,
            postProcessingModelValidation,
            "Model name is required when post-processing is enabled");

        // Dataset file path validation
        var datasetPathValidation = this.WhenAnyValue(
                x => x.DatasetSavingEnabledInput,
                x => x.DatasetFilePathInput,
                (enabled, path) => new { enabled, path })
            .Select(state =>
            {
                if (!state.enabled)
                    return ValidationState.Valid;

                if (string.IsNullOrWhiteSpace(state.path))
                    return new ValidationState(false, "Dataset file is required when dataset saving is enabled");

                try
                {
                    var dir = Path.GetDirectoryName(state.path);
                    if (string.IsNullOrEmpty(dir))
                        return new ValidationState(false, "Invalid dataset file path");
                    if (!Directory.Exists(dir))
                        return new ValidationState(false, "Directory for dataset file does not exist");

                    // Verify access without creating an empty dataset file on disk
                    if (File.Exists(state.path))
                    {
                        using var _ = File.Open(state.path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    }
                    else
                    {
                        var probePath = Path.Combine(dir, $".dataset_probe_{Guid.NewGuid():N}.tmp");
                        using var _ = File.Create(probePath, 1, FileOptions.DeleteOnClose);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    return new ValidationState(false, "No permission to write dataset file");
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Error validating dataset path: {Path}", state.path);
                    return new ValidationState(false, $"Error validating dataset path: {ex.Message}");
                }

                return ValidationState.Valid;
            });
        this.ValidationRule(vm => vm.DatasetFilePathInput, datasetPathValidation);
    }

    private void SetupSettingsSynchronization()
    {
        // Single atomic inbound subscription from SettingsService -> VM inputs
        _subscriptions.Add(_settingsService.Settings
            .Subscribe(settings =>
            {
                if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(() => ApplySettingsToInputs(settings));
                }
                else
                {
                    ApplySettingsToInputs(settings);
                }
            }));

        // Propagate input changes back to settings service.
        // Strict operator order: DistinctUntilChanged() MUST precede Where(_ => !_isApplyingSettings)
        // so programmatic preset switches are recorded and manual edits back to a prior value are never swallowed.
        _subscriptions.Add(this.WhenAnyValue(x => x.ServerAddressInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                ConnectionPresetBar.CommitPendingCreation();
                _settingsService.ServerAddress = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.ApiKeyInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                ConnectionPresetBar.CommitPendingCreation();
                _settingsService.ApiKey = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.ModelInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                ConnectionPresetBar.CommitPendingCreation();
                _settingsService.Model = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.LanguageInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                ConnectionPresetBar.CommitPendingCreation();
                _settingsService.Language = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.PromptInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                ConnectionPresetBar.CommitPendingCreation();
                _settingsService.Prompt = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.UseJsonTranscriptionResponseInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                ConnectionPresetBar.CommitPendingCreation();
                _settingsService.UseJsonTranscriptionResponse = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.SaveAudioFileInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.SaveAudioFile = value));

        // Only update audio file path when it's valid or save is disabled
        _subscriptions.Add(this.WhenAnyValue(x => x.AudioFilePathInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Where(_ => !this.GetErrors(nameof(AudioFilePathInput)).Cast<string>().Any() || !SaveAudioFileInput)
            .Subscribe(value => _settingsService.AudioFilePath = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.UseWavFormatInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.UseWavFormat = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.KeepLastRecordingInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.KeepLastRecording = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.PreferredCaptureDeviceInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.PreferredCaptureDevice = value));

        // Map selected item to stored preferred device (empty means system default)
        _subscriptions.Add(this.WhenAnyValue(x => x.SelectedCaptureDeviceItem)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(selected =>
            {
                if (string.Equals(selected, DefaultDeviceLabel, StringComparison.Ordinal))
                {
                    PreferredCaptureDeviceInput = string.Empty;
                }
                else if (!string.IsNullOrEmpty(selected))
                {
                    var clean = selected.Replace(UnavailableSuffix, string.Empty, StringComparison.Ordinal);
                    PreferredCaptureDeviceInput = clean;
                }
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.OutputTypeInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                _settingsService.OutputType = value;
                IsWaylandImeSelected = value == ResultOutputType.WaylandInputMethod;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.WaylandImeFallbackTypeInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.WaylandImeFallbackType = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.WaylandImeAlwaysRunFallbackInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.WaylandImeAlwaysRunFallback = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.PostProcessingEnabledInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.PostProcessingEnabled = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.PostProcessingApiUrlInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                PostProcessingPresetBar.CommitPendingCreation();
                _settingsService.PostProcessingApiUrl = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.PostProcessingModelNameInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                PostProcessingPresetBar.CommitPendingCreation();
                _settingsService.PostProcessingModelName = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.PostProcessingApiKeyInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                PostProcessingPresetBar.CommitPendingCreation();
                _settingsService.PostProcessingApiKey = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.PostProcessingPromptInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                PostProcessingPresetBar.CommitPendingCreation();
                _settingsService.PostProcessingPrompt = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.DatasetSavingEnabledInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                PostProcessingPresetBar.CommitPendingCreation();
                _settingsService.DatasetSavingEnabled = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.DatasetFilePathInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value =>
            {
                PostProcessingPresetBar.CommitPendingCreation();
                _settingsService.DatasetFilePath = value;
            }));

        _subscriptions.Add(this.WhenAnyValue(x => x.CompletionHookEnabledInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.CompletionHookEnabled = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.CompletionHookCommandInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.CompletionHookCommand = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.GlobalHotkeyEnabledInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.GlobalHotkeyEnabled = value));

        _subscriptions.Add(this.WhenAnyValue(x => x.GlobalHotkeyInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => _settingsService.GlobalHotkey = value));

        // Timeouts: propagate VM -> settings with enable/disable mapping
        _subscriptions.Add(this.WhenAnyValue(x => x.RecordingTimeoutEnabledInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(enabled => OnTimeoutToggleChanged(
                enabled,
                () => RecordingTimeoutMinutesInput,
                v => RecordingTimeoutMinutesInput = v,
                v => _settingsService.RecordingTimeoutMinutes = v)));

        _subscriptions.Add(this.WhenAnyValue(x => x.TranscribingTimeoutEnabledInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(enabled => OnTimeoutToggleChanged(
                enabled,
                () => TranscribingTimeoutMinutesInput,
                v => TranscribingTimeoutMinutesInput = v,
                v => _settingsService.TranscribingTimeoutMinutes = v)));

        _subscriptions.Add(this.WhenAnyValue(x => x.PostProcessingTimeoutEnabledInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(enabled => OnTimeoutToggleChanged(
                enabled,
                () => PostProcessingTimeoutMinutesInput,
                v => PostProcessingTimeoutMinutesInput = v,
                v => _settingsService.PostProcessingTimeoutMinutes = v)));

        _subscriptions.Add(this.WhenAnyValue(x => x.RecordingTimeoutMinutesInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => OnTimeoutMinutesChanged(
                value,
                RecordingTimeoutEnabledInput,
                v => RecordingTimeoutMinutesInput = v,
                v => _settingsService.RecordingTimeoutMinutes = v)));

        _subscriptions.Add(this.WhenAnyValue(x => x.TranscribingTimeoutMinutesInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => OnTimeoutMinutesChanged(
                value,
                TranscribingTimeoutEnabledInput,
                v => TranscribingTimeoutMinutesInput = v,
                v => _settingsService.TranscribingTimeoutMinutes = v)));

        _subscriptions.Add(this.WhenAnyValue(x => x.PostProcessingTimeoutMinutesInput)
            .DistinctUntilChanged()
            .Where(_ => !_isApplyingSettings)
            .Subscribe(value => OnTimeoutMinutesChanged(
                value,
                PostProcessingTimeoutEnabledInput,
                v => PostProcessingTimeoutMinutesInput = v,
                v => _settingsService.PostProcessingTimeoutMinutes = v)));
    }

    private void ApplySettingsToInputs(AppSettings s)
    {
        _isApplyingSettings = true;
        try
        {
            if (ServerAddressInput != s.ServerAddress) ServerAddressInput = s.ServerAddress;
            if (ApiKeyInput != s.ApiKey) ApiKeyInput = s.ApiKey;
            if (ModelInput != s.Model) ModelInput = s.Model;
            if (LanguageInput != s.Language) LanguageInput = s.Language;
            if (PromptInput != s.Prompt) PromptInput = s.Prompt;
            if (UseJsonTranscriptionResponseInput != s.UseJsonTranscriptionResponse) UseJsonTranscriptionResponseInput = s.UseJsonTranscriptionResponse;

            if (SaveAudioFileInput != s.SaveAudioFile) SaveAudioFileInput = s.SaveAudioFile;
            if (AudioFilePathInput != s.AudioFilePath) AudioFilePathInput = s.AudioFilePath;
            if (UseWavFormatInput != s.UseWavFormat) UseWavFormatInput = s.UseWavFormat;
            if (KeepLastRecordingInput != s.KeepLastRecording) KeepLastRecordingInput = s.KeepLastRecording;
            if (PreferredCaptureDeviceInput != s.PreferredCaptureDevice) PreferredCaptureDeviceInput = s.PreferredCaptureDevice;
            if (OutputTypeInput != s.OutputType) OutputTypeInput = s.OutputType;
            var isWaylandIme = s.OutputType == ResultOutputType.WaylandInputMethod;
            if (IsWaylandImeSelected != isWaylandIme) IsWaylandImeSelected = isWaylandIme;
            if (WaylandImeFallbackTypeInput != s.WaylandImeFallbackType) WaylandImeFallbackTypeInput = s.WaylandImeFallbackType;
            if (WaylandImeAlwaysRunFallbackInput != s.WaylandImeAlwaysRunFallback) WaylandImeAlwaysRunFallbackInput = s.WaylandImeAlwaysRunFallback;

            if (PostProcessingEnabledInput != s.PostProcessingEnabled) PostProcessingEnabledInput = s.PostProcessingEnabled;
            if (PostProcessingApiUrlInput != s.PostProcessingApiUrl) PostProcessingApiUrlInput = s.PostProcessingApiUrl;
            if (PostProcessingModelNameInput != s.PostProcessingModelName) PostProcessingModelNameInput = s.PostProcessingModelName;
            if (PostProcessingApiKeyInput != s.PostProcessingApiKey) PostProcessingApiKeyInput = s.PostProcessingApiKey;
            if (PostProcessingPromptInput != s.PostProcessingPrompt) PostProcessingPromptInput = s.PostProcessingPrompt;

            // Update dataset fields in safe order so validation never evaluates (true, oldPath)
            if (!s.DatasetSavingEnabled)
            {
                if (DatasetSavingEnabledInput) DatasetSavingEnabledInput = false;
                if (DatasetFilePathInput != s.DatasetFilePath) DatasetFilePathInput = s.DatasetFilePath;
            }
            else
            {
                if (DatasetFilePathInput != s.DatasetFilePath) DatasetFilePathInput = s.DatasetFilePath;
                if (!DatasetSavingEnabledInput) DatasetSavingEnabledInput = true;
            }

            var recTimeoutEnabled = s.RecordingTimeoutMinutes > 0;
            if (RecordingTimeoutEnabledInput != recTimeoutEnabled) RecordingTimeoutEnabledInput = recTimeoutEnabled;
            if (recTimeoutEnabled && RecordingTimeoutMinutesInput != s.RecordingTimeoutMinutes) RecordingTimeoutMinutesInput = s.RecordingTimeoutMinutes;

            var transTimeoutEnabled = s.TranscribingTimeoutMinutes > 0;
            if (TranscribingTimeoutEnabledInput != transTimeoutEnabled) TranscribingTimeoutEnabledInput = transTimeoutEnabled;
            if (transTimeoutEnabled && TranscribingTimeoutMinutesInput != s.TranscribingTimeoutMinutes) TranscribingTimeoutMinutesInput = s.TranscribingTimeoutMinutes;

            var ppTimeoutEnabled = s.PostProcessingTimeoutMinutes > 0;
            if (PostProcessingTimeoutEnabledInput != ppTimeoutEnabled) PostProcessingTimeoutEnabledInput = ppTimeoutEnabled;
            if (ppTimeoutEnabled && PostProcessingTimeoutMinutesInput != s.PostProcessingTimeoutMinutes) PostProcessingTimeoutMinutesInput = s.PostProcessingTimeoutMinutes;

            if (CompletionHookEnabledInput != s.CompletionHookEnabled) CompletionHookEnabledInput = s.CompletionHookEnabled;
            if (CompletionHookCommandInput != s.CompletionHookCommand) CompletionHookCommandInput = s.CompletionHookCommand;
            if (GlobalHotkeyEnabledInput != s.GlobalHotkeyEnabled) GlobalHotkeyEnabledInput = s.GlobalHotkeyEnabled;
            if (GlobalHotkeyInput != s.GlobalHotkey) GlobalHotkeyInput = s.GlobalHotkey;
        }
        finally
        {
            _isApplyingSettings = false;
        }
    }

    private static int ClampTimeout(int value) => value < 1 ? 1 : value;

    private void OnTimeoutToggleChanged(
        bool enabled,
        Func<int> getVmMinutes,
        Action<int> setVmMinutes,
        Action<int> setSettingsMinutes)
    {
        if (enabled)
        {
            var v = ClampTimeout(getVmMinutes());
            if (v != getVmMinutes()) setVmMinutes(v);
            setSettingsMinutes(v);
        }
        else
        {
            setSettingsMinutes(-1);
        }
    }

    private void OnTimeoutMinutesChanged(
        int value,
        bool enabled,
        Action<int> setVmMinutes,
        Action<int> setSettingsMinutes)
    {
        if (!enabled) return;
        var v = ClampTimeout(value);
        if (v != value) setVmMinutes(v);
        setSettingsMinutes(v);
    }
    
    // Select folder using dialog
    private async Task SelectFolderAsync()
    {
        try
        {
            // Find the main window
            var mainWindow = Application.Current?.ApplicationLifetime is 
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                    ? desktop.MainWindow
                    : null;
                
            if (mainWindow == null)
            {
                _logger.Error("Could not get main window for folder dialog");
                return;
            }
            
            // Use the StorageProvider API
            var options = new FolderPickerOpenOptions
            {
                Title = "Select Folder for Audio Files",
                AllowMultiple = false
            };
            
            var folders = await mainWindow.StorageProvider.OpenFolderPickerAsync(options);
            if (folders.Count > 0)
            {
                var folder = folders[0];
                var folderPath = folder.TryGetLocalPath();
                
                if (!string.IsNullOrEmpty(folderPath))
                {
                    AudioFilePathInput = folderPath;
                }
                else
                {
                    _logger.Warning("Selected folder does not have a local path");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Error selecting folder");
        }
    }

    private async Task SelectDatasetFileAsync()
    {
        try
        {
            var mainWindow = Application.Current?.ApplicationLifetime is 
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                    ? desktop.MainWindow
                    : null;
            if (mainWindow == null)
            {
                _logger.Error("Could not get main window for save file dialog");
                return;
            }

            var options = new FilePickerSaveOptions
            {
                Title = "Select Dataset File",
                SuggestedFileName = string.IsNullOrWhiteSpace(DatasetFilePathInput)
                    ? "dataset.txt"
                    : Path.GetFileName(DatasetFilePathInput),
                ShowOverwritePrompt = false,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Text files") { Patterns = [ "*.txt" ] },
                    new FilePickerFileType("All files") { Patterns = [ "*.*" ] }
                }
            };

            var result = await mainWindow.StorageProvider.SaveFilePickerAsync(options);
            if (result != null)
            {
                var path = result.TryGetLocalPath();
                if (!string.IsNullOrEmpty(path))
                {
                    DatasetFilePathInput = path;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Error selecting dataset file");
        }
    }

    private void InitializeCaptureDeviceListSkeleton()
    {
        var items = new List<string> { DefaultDeviceLabel };

        if (!string.IsNullOrWhiteSpace(PreferredCaptureDeviceInput))
        {
            items.Add(PreferredCaptureDeviceInput);
            SelectedCaptureDeviceItem = PreferredCaptureDeviceInput;
        }
        else
        {
            SelectedCaptureDeviceItem = DefaultDeviceLabel;
        }

        AvailableCaptureDevices = items.ToArray();
    }

    private Task RefreshCaptureDevicesAsync()
    {
        try
        {
            var devices = new List<string> { DefaultDeviceLabel };

            if (_audioService != null)
            {
                var captureDevices = _audioService.GetCaptureDevices();
                foreach (var dev in captureDevices)
                {
                    if (!string.IsNullOrWhiteSpace(dev.Name))
                        devices.Add(dev.Name);
                }
            }

            devices = devices.Distinct(StringComparer.Ordinal).ToList();

            if (!string.IsNullOrWhiteSpace(PreferredCaptureDeviceInput) &&
                !devices.Contains(PreferredCaptureDeviceInput, StringComparer.Ordinal))
            {
                devices.Add(PreferredCaptureDeviceInput + UnavailableSuffix);
            }

            AvailableCaptureDevices = devices.ToArray();

            if (string.IsNullOrWhiteSpace(PreferredCaptureDeviceInput))
            {
                SelectedCaptureDeviceItem = DefaultDeviceLabel;
            }
            else
            {
                var exact = PreferredCaptureDeviceInput;
                if (devices.Contains(exact, StringComparer.Ordinal))
                {
                    SelectedCaptureDeviceItem = exact;
                }
                else
                {
                    SelectedCaptureDeviceItem = exact + UnavailableSuffix;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to refresh capture devices");
        }

        return Task.CompletedTask;
    }
    
    // Clean up resources
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _subscriptions.Dispose();
            ConnectionPresetBar?.Dispose();
            PostProcessingPresetBar?.Dispose();
            SelectFolderCommand?.Dispose();
            SelectDatasetFileCommand?.Dispose();
            RefreshCaptureDevicesCommand?.Dispose();
            ClearGlobalHotkeyCommand?.Dispose();
        }
        base.Dispose(disposing);
    }
}
