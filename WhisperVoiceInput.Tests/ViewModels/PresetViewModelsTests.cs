using System.Collections.Specialized;
using System.Reactive.Linq;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using FluentAssertions;
using NUnit.Framework;
using Serilog;
using Serilog.Core;
using WhisperVoiceInput.Services;
using WhisperVoiceInput.ViewModels;
using WhisperVoiceInput.Views;

namespace WhisperVoiceInput.Tests.ViewModels;

[TestFixture]
public class PresetViewModelsTests
{
    private string _tempDir = null!;
    private string _settingsPath = null!;
    private Logger _logger = null!;
    private SettingsService _settingsService = null!;
    private MainWindowViewModel _viewModel = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wvi_preset_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
        _logger = new LoggerConfiguration()
            .MinimumLevel.Fatal()
            .CreateLogger();
        _settingsService = new SettingsService(_logger, _settingsPath);
        _viewModel = new MainWindowViewModel(_logger, _settingsService);
    }

    [TearDown]
    public void TearDown()
    {
        _viewModel?.Dispose();
        _settingsService?.Dispose();
        _logger?.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [AvaloniaTest]
    public void Should_Roll_Back_Newly_Created_Or_Copied_Preset_When_Cancelled_Before_Confirm_Or_Field_Edit()
    {
        var originalId = _settingsService.ActiveConnectionPresetId;
        var bar = _viewModel.ConnectionPresetBar;

        // New -> CancelRenameCommand deletes draft and restores original
        bar.NewPresetCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsRenameMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Should().HaveCount(2);
        _settingsService.ActiveConnectionPresetId.Should().NotBe(originalId);

        bar.CancelRenameCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsBrowseMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Should().ContainSingle();
        _settingsService.ActiveConnectionPresetId.Should().Be(originalId);
        bar.SelectedPreset?.Id.Should().Be(originalId);

        // Copy -> CancelRenameCommand deletes copy and restores original
        bar.CopyPresetCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsRenameMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Should().HaveCount(2);
        _settingsService.ActiveConnectionPresetId.Should().NotBe(originalId);

        bar.CancelRenameCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsBrowseMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Should().ContainSingle();
        _settingsService.ActiveConnectionPresetId.Should().Be(originalId);
        bar.SelectedPreset?.Id.Should().Be(originalId);
    }

    [AvaloniaTest]
    public void Should_Keep_Newly_Created_Preset_When_Field_Edited_Before_Cancel_Rename()
    {
        var originalId = _settingsService.ActiveConnectionPresetId;
        var bar = _viewModel.ConnectionPresetBar;

        bar.NewPresetCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsRenameMode.Should().BeTrue();
        var createdId = _settingsService.ActiveConnectionPresetId;
        createdId.Should().NotBe(originalId);

        // Editing a field commits pending creation so Escape/Cancel will NOT delete it
        _viewModel.ModelInput = "whisper-edited";
        DrainUiThread();

        bar.CancelRenameCommand.Execute().Subscribe();
        DrainUiThread();

        bar.IsBrowseMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Should().HaveCount(2);
        _settingsService.ActiveConnectionPresetId.Should().Be(createdId);
        _settingsService.ConnectionPresets.Single(p => p.Id == createdId).Model.Should().Be("whisper-edited");
    }

    [AvaloniaTest]
    public void Should_Block_Blank_Or_Duplicate_Names_In_PresetBarViewModel_With_Validation_Message()
    {
        var second = _settingsService.CreateConnectionPreset("Second");
        DrainUiThread();
        var bar = _viewModel.ConnectionPresetBar;

        bar.BeginRenameCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsRenameMode.Should().BeTrue();

        // Blank name
        bar.EditNameInput = "   ";
        bar.HasRenameError.Should().BeTrue();
        bar.RenameErrorMessage.Should().NotBeNullOrWhiteSpace();
        bar.ConfirmRenameCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();

        // Case-insensitive collision with another preset ("Default")
        bar.EditNameInput = "default";
        bar.HasRenameError.Should().BeTrue();
        bar.RenameErrorMessage.Should().NotBeNullOrWhiteSpace();
        bar.ConfirmRenameCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();

        // Case-only rename of the same preset ("Second" -> "second") is allowed
        bar.EditNameInput = "second";
        bar.HasRenameError.Should().BeFalse();
        bar.RenameErrorMessage.Should().BeEmpty();
        bar.ConfirmRenameCommand.CanExecute.FirstAsync().Wait().Should().BeTrue();

        bar.ConfirmRenameCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsBrowseMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Single(p => p.Id == second.Id).Name.Should().Be("second");
    }

    [AvaloniaTest]
    public void Should_Require_Inline_Confirmation_Before_Deleting_Preset_And_Support_Cancel()
    {
        var originalId = _settingsService.ActiveConnectionPresetId;
        var extra = _settingsService.CreateConnectionPreset("Disposable");
        DrainUiThread();
        var bar = _viewModel.ConnectionPresetBar;

        bar.CanDelete.Should().BeTrue();
        bar.RequestDeleteCommand.Execute().Subscribe();
        DrainUiThread();

        bar.IsConfirmDeleteMode.Should().BeTrue();
        bar.DeleteConfirmationText.Should().Contain("Disposable");
        _settingsService.ConnectionPresets.Should().HaveCount(2);

        // Cancel delete leaves both presets intact
        bar.CancelDeleteCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsBrowseMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Should().HaveCount(2);

        // Confirm delete removes the preset and returns to browse mode
        bar.RequestDeleteCommand.Execute().Subscribe();
        DrainUiThread();
        bar.ConfirmDeleteCommand.Execute().Subscribe();
        DrainUiThread();

        bar.IsBrowseMode.Should().BeTrue();
        _settingsService.ConnectionPresets.Should().ContainSingle().Which.Id.Should().Be(originalId);
        bar.CanDelete.Should().BeFalse();
        _settingsService.ConnectionPresets.Any(p => p.Id == extra.Id).Should().BeFalse();
    }

    [AvaloniaTest]
    public void Should_Not_Swallow_Edit_Back_To_Previous_Preset_Value_After_Preset_Switch()
    {
        var presetAId = _settingsService.ActiveConnectionPresetId;
        _settingsService.Model = "whisper-a";
        var presetB = _settingsService.CreateConnectionPreset("Preset B");
        _settingsService.Model = "whisper-b";

        // Switch back to A, then switch A -> B
        _settingsService.SelectConnectionPreset(presetAId).Should().BeTrue();
        DrainUiThread();
        _viewModel.ModelInput.Should().Be("whisper-a");

        _settingsService.SelectConnectionPreset(presetB.Id).Should().BeTrue();
        DrainUiThread();
        _viewModel.ModelInput.Should().Be("whisper-b");

        // User edits ModelInput on Preset B back to "whisper-a" (same value A had!)
        _viewModel.ModelInput = "whisper-a";
        DrainUiThread();

        _settingsService.Model.Should().Be("whisper-a");
        _settingsService.ConnectionPresets.Single(p => p.Id == presetB.Id).Model.Should().Be("whisper-a");
        _settingsService.ConnectionPresets.Single(p => p.Id == presetAId).Model.Should().Be("whisper-a");
    }

    [AvaloniaTest]
    public void Should_Not_Create_Empty_Dataset_File_On_Disk_When_Switching_PostProcessing_Presets()
    {
        var ppAId = _settingsService.ActivePostProcessingPresetId;
        _settingsService.DatasetSavingEnabled = false;
        _settingsService.DatasetFilePath = string.Empty;

        var datasetPath = Path.Combine(_tempDir, "nonexistent_dataset.txt");
        var ppB = _settingsService.CreatePostProcessingPreset("With Dataset");
        _settingsService.DatasetFilePath = datasetPath;
        _settingsService.DatasetSavingEnabled = true;

        // Start on A where dataset saving is off
        _settingsService.SelectPostProcessingPreset(ppAId).Should().BeTrue();
        DrainUiThread();
        File.Exists(datasetPath).Should().BeFalse();

        // Switch to B where DatasetSavingEnabled = true and DatasetFilePath does not exist yet
        _settingsService.SelectPostProcessingPreset(ppB.Id).Should().BeTrue();
        DrainUiThread();

        _viewModel.DatasetSavingEnabledInput.Should().BeTrue();
        _viewModel.DatasetFilePathInput.Should().Be(datasetPath);
        _viewModel.GetErrors(nameof(MainWindowViewModel.DatasetFilePathInput)).Cast<object>().Should().BeEmpty();
        File.Exists(datasetPath).Should().BeFalse();
    }

    [AvaloniaTest]
    public void Should_Not_Rebuild_ComboBox_Presets_Collection_When_Editing_Preset_Fields()
    {
        var connChanges = 0;
        var ppChanges = 0;
        NotifyCollectionChangedEventHandler onConnChanged = (_, _) => connChanges++;
        NotifyCollectionChangedEventHandler onPpChanged = (_, _) => ppChanges++;

        _viewModel.ConnectionPresetBar.Presets.CollectionChanged += onConnChanged;
        _viewModel.PostProcessingPresetBar.Presets.CollectionChanged += onPpChanged;
        try
        {
            _viewModel.ModelInput = "whisper-turbo";
            _viewModel.PromptInput = "Domain glossary";
            _viewModel.ApiKeyInput = "sk-123";
            _viewModel.PostProcessingModelNameInput = "gpt-4o-mini";
            _viewModel.PostProcessingPromptInput = "Keep concise";
            _viewModel.PostProcessingApiKeyInput = "sk-pp-456";
            DrainUiThread();

            connChanges.Should().Be(0);
            ppChanges.Should().Be(0);
        }
        finally
        {
            _viewModel.ConnectionPresetBar.Presets.CollectionChanged -= onConnChanged;
            _viewModel.PostProcessingPresetBar.Presets.CollectionChanged -= onPpChanged;
        }
    }

    [AvaloniaTest]
    public void Should_Preserve_SelectedPreset_And_Reset_Transient_Mode_Across_MainWindow_Close_And_Reopen()
    {
        var activeId = _settingsService.ActiveConnectionPresetId;
        var bar = _viewModel.ConnectionPresetBar;

        var window1 = new MainWindow { DataContext = _viewModel };
        window1.Show();
        DrainUiThread();

        bar.SelectedPreset.Should().NotBeNull();
        bar.SelectedPreset!.Id.Should().Be(activeId);

        bar.BeginRenameCommand.Execute().Subscribe();
        DrainUiThread();
        bar.IsRenameMode.Should().BeTrue();

        window1.Close();
        DrainUiThread();

        bar.IsBrowseMode.Should().BeTrue();

        var window2 = new MainWindow { DataContext = _viewModel };
        try
        {
            window2.Show();
            DrainUiThread();

            bar.IsBrowseMode.Should().BeTrue();
            bar.SelectedPreset.Should().NotBeNull();
            bar.SelectedPreset!.Id.Should().Be(activeId);
        }
        finally
        {
            window2.Close();
            DrainUiThread();
        }
    }

    private static void DrainUiThread()
    {
        Dispatcher.UIThread.RunJobs();
    }
}
