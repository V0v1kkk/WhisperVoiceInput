using System.Reactive.Linq;
using System.Reactive.Subjects;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using Serilog;
using WhisperVoiceInput.Abstractions;
using WhisperVoiceInput.Actors;
using WhisperVoiceInput.Messages;
using WhisperVoiceInput.Models;
using WhisperVoiceInput.ViewModels;

namespace WhisperVoiceInput.Tests.ViewModels;

[TestFixture]
public class ApplicationViewModelTests
{
    private Subject<StateUpdatedEvent> _stateSubject = null!;
    private Subject<ReprocessAvailableEvent> _reprocessSubject = null!;
    private Mock<IPipelineController> _pipelineControllerMock = null!;
    private Mock<IStateObservableFactory> _stateObservableFactoryMock = null!;
    private Mock<ISettingsService> _settingsServiceMock = null!;
    private Mock<IRecordingToggler> _recordingTogglerMock = null!;
    private Mock<IClipboardService> _clipboardServiceMock = null!;
    private Mock<IGlobalHotkeyService> _globalHotkeyServiceMock = null!;
    private Mock<ILogBufferService> _logBufferServiceMock = null!;
    private Mock<IClassicDesktopStyleApplicationLifetime> _lifetimeMock = null!;
    private MainWindowViewModel _mainWindowViewModel = null!;
    private ApplicationViewModel _viewModel = null!;

    [SetUp]
    public void SetUp()
    {
        _stateSubject = new Subject<StateUpdatedEvent>();
        _reprocessSubject = new Subject<ReprocessAvailableEvent>();

        _pipelineControllerMock = new Mock<IPipelineController>();
        _stateObservableFactoryMock = new Mock<IStateObservableFactory>();
        _stateObservableFactoryMock
            .Setup(f => f.GetStateObservable())
            .Returns(_stateSubject);
        _stateObservableFactoryMock
            .Setup(f => f.GetReprocessAvailableObservable())
            .Returns(_reprocessSubject);

        _settingsServiceMock = new Mock<ISettingsService>();

        _recordingTogglerMock = new Mock<IRecordingToggler>();
        _clipboardServiceMock = new Mock<IClipboardService>();
        _globalHotkeyServiceMock = new Mock<IGlobalHotkeyService>();
        _logBufferServiceMock = new Mock<ILogBufferService>();
        _lifetimeMock = new Mock<IClassicDesktopStyleApplicationLifetime>();

        _mainWindowViewModel = new MainWindowViewModel();
        _mainWindowViewModel.KeepLastRecordingInput = false;

        _viewModel = CreateViewModel();
        DrainUiThread();
    }

    [TearDown]
    public void TearDown()
    {
        _viewModel?.Dispose();
        _mainWindowViewModel?.Dispose();
        _stateSubject?.Dispose();
        _reprocessSubject?.Dispose();
    }

    [AvaloniaTest]
    public void Should_Report_PipelineBusy_When_AppState_Is_Recording()
    {
        EmitState(AppState.Recording);

        _viewModel.IsPipelineBusy.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Should_Report_Not_PipelineBusy_When_AppState_Is_Idle()
    {
        EmitState(AppState.Idle);

        _viewModel.IsPipelineBusy.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Should_Allow_Cancel_When_Pipeline_Is_Busy()
    {
        EmitState(AppState.Recording);

        _viewModel.CancelCommand.CanExecute.FirstAsync().Wait().Should().BeTrue();
    }

    [AvaloniaTest]
    public void Should_Block_Cancel_When_AppState_Is_Idle()
    {
        EmitState(AppState.Idle);

        _viewModel.CancelCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();
    }

    [AvaloniaTest]
    public void Should_Block_Reprocess_When_AppState_Is_Busy()
    {
        EmitState(AppState.Transcribing);

        _viewModel.ReprocessCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();
    }

    [AvaloniaTest]
    public void Should_Allow_Reprocess_When_AppState_Is_Idle_And_Conditions_Met()
    {
        _mainWindowViewModel.KeepLastRecordingInput = true;
        EmitState(AppState.Idle);
        EmitReprocessAvailable(true);

        _viewModel.ReprocessCommand.CanExecute.FirstAsync().Wait().Should().BeTrue();
    }

    [AvaloniaTest]
    public void Should_Not_Send_CancelCommand_When_Not_Busy()
    {
        EmitState(AppState.Idle);

        _viewModel.CancelCommand.Execute().Subscribe();

        _pipelineControllerMock.Verify(c => c.CancelPipeline(), Times.Never);
    }

    [AvaloniaTest]
    public void Should_Send_CancelCommand_When_Busy()
    {
        EmitState(AppState.Recording);

        _viewModel.CancelCommand.Execute().Subscribe();

        _pipelineControllerMock.Verify(c => c.CancelPipeline(), Times.Once);
    }

    [AvaloniaTest]
    public void Should_Not_Send_ReprocessCommand_When_Conditions_Not_Met()
    {
        EmitState(AppState.Idle);

        _viewModel.ReprocessCommand.Execute().Subscribe();

        _pipelineControllerMock.Verify(c => c.Reprocess(), Times.Never);
    }

    [AvaloniaTest]
    public void Should_Send_ReprocessCommand_When_Conditions_Met()
    {
        _mainWindowViewModel.KeepLastRecordingInput = true;
        EmitState(AppState.Idle);
        EmitReprocessAvailable(true);

        _viewModel.ReprocessCommand.Execute().Subscribe();

        _pipelineControllerMock.Verify(c => c.Reprocess(), Times.Once);
    }

    [AvaloniaTest]
    public void Should_Hide_Ime_Restart_Outside_Wayland_Even_When_Ime_Is_Configured()
    {
        _mainWindowViewModel.OutputTypeInput = ResultOutputType.WaylandInputMethod;
        _viewModel.IsWaylandImeRestartVisible.Should().BeFalse();
        _viewModel.RestartWaylandImeCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();
    }

    [AvaloniaTest]
    public void Should_Restart_Only_Ime_While_Idle_And_Keep_Reprocess_Available()
    {
        var client = new Mock<IWaylandInputMethodClient>();
        using var vm = CreateViewModel(client.Object);
        vm.IsWaylandImeRestartVisible.Should().BeTrue();
        vm.RestartWaylandImeCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();
        _mainWindowViewModel.OutputTypeInput = ResultOutputType.WaylandInputMethod;
        _mainWindowViewModel.KeepLastRecordingInput = true;
        EmitReprocessAvailable(true);
        EmitState(AppState.Recording);
        vm.RestartWaylandImeCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();
        EmitState(AppState.Idle);
        vm.RestartWaylandImeCommand.CanExecute.FirstAsync().Wait().Should().BeTrue();
        vm.RestartWaylandImeCommand.Execute().Subscribe();
        DrainUiThread();

        client.Verify(x => x.Restart(), Times.Once);
        client.VerifyNoOtherCalls();
        _pipelineControllerMock.VerifyNoOtherCalls();
        vm.ReprocessCommand.CanExecute.FirstAsync().Wait().Should().BeTrue();
        _mainWindowViewModel.OutputTypeInput.Should().Be(ResultOutputType.WaylandInputMethod);
    }

    private ApplicationViewModel CreateViewModel(IWaylandInputMethodClient? client = null)
    {
        var logger = new LoggerConfiguration()
            .MinimumLevel.Fatal()
            .CreateLogger();

        return new ApplicationViewModel(
            _lifetimeMock.Object,
            logger,
            _mainWindowViewModel,
            _recordingTogglerMock.Object,
            _pipelineControllerMock.Object,
            _stateObservableFactoryMock.Object,
            _clipboardServiceMock.Object,
            _globalHotkeyServiceMock.Object,
            _logBufferServiceMock.Object, waylandClient: client);
    }

    private void EmitState(AppState state)
    {
        _stateSubject.OnNext(new StateUpdatedEvent(state));
        DrainUiThread();
    }

    private void EmitReprocessAvailable(bool isAvailable)
    {
        _reprocessSubject.OnNext(new ReprocessAvailableEvent(isAvailable));
        DrainUiThread();
    }

    private static void DrainUiThread()
    {
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void Should_Format_Tray_Headers_With_Active_Preset_Names_And_Off_Indicator_And_Truncate_Long_Names()
    {
        var longConnName = "Very Long Connection Preset Name"; // 32 chars -> truncated to 24 with '…'
        var longPpName = "Very Long Post Processing Name";     // 30 chars -> truncated to 24 with '…'
        var initial = CreatePresetSettings(
            connName1: longConnName,
            ppName1: longPpName,
            postProcessingEnabled: false);

        using var settingsSubject = new BehaviorSubject<AppSettings>(initial);
        using var vm = CreateViewModelWithSettings(CreateSettingsMock(settingsSubject).Object);
        DrainUiThread();

        vm.ConnectionMenuHeader.Should().Be("Connection: Very Long Connection Pr…");
        vm.PostProcessingMenuHeader.Should().Be("Post-Processing (Off): Very Long Post Processi…");

        // Switch active presets to short names and enable post-processing
        settingsSubject.OnNext(initial with
        {
            ActiveConnectionPresetId = initial.ConnectionPresets[1].Id,
            ActivePostProcessingPresetId = initial.PostProcessingPresets[1].Id,
            PostProcessingEnabled = true
        });
        DrainUiThread();

        vm.ConnectionMenuHeader.Should().Be("Connection: Groq");
        vm.PostProcessingMenuHeader.Should().Be("Post-Processing: Translate");
    }

    [AvaloniaTest]
    public void Should_Toggle_PostProcessingEnabled_From_Tray_Submenu_CheckBox()
    {
        var initial = CreatePresetSettings(postProcessingEnabled: false);
        using var settingsSubject = new BehaviorSubject<AppSettings>(initial);
        var settingsMock = CreateSettingsMock(settingsSubject);

        using var vm = CreateViewModelWithSettings(settingsMock.Object);
        DrainUiThread();

        vm.PostProcessingPresetsMenu.Items.Should().HaveCount(4); // CheckBox + Separator + 2 Radio items
        var enableItem = vm.PostProcessingPresetsMenu.Items[0].Should().BeOfType<NativeMenuItem>().Subject;
        enableItem.ToggleType.Should().Be(MenuItemToggleType.CheckBox);
        enableItem.IsChecked.Should().BeFalse();
        vm.PostProcessingPresetsMenu.Items[1].Should().BeOfType<NativeMenuItemSeparator>();

        ((INativeMenuItemExporterEventsImplBridge)enableItem).RaiseClicked();
        DrainUiThread();

        settingsSubject.Value.PostProcessingEnabled.Should().BeTrue();
        enableItem.IsChecked.Should().BeTrue();
        vm.PostProcessingMenuHeader.Should().Be("Post-Processing: Cleanup");

        ((INativeMenuItemExporterEventsImplBridge)enableItem).RaiseClicked();
        DrainUiThread();

        settingsSubject.Value.PostProcessingEnabled.Should().BeFalse();
        enableItem.IsChecked.Should().BeFalse();
        vm.PostProcessingMenuHeader.Should().Be("Post-Processing (Off): Cleanup");
    }

    [AvaloniaTest]
    public void Should_Select_Preset_When_Tray_Radio_Item_Clicked_And_Reassert_When_Already_Active_Clicked()
    {
        var initial = CreatePresetSettings(postProcessingEnabled: true);
        using var settingsSubject = new BehaviorSubject<AppSettings>(initial);
        var settingsMock = CreateSettingsMock(settingsSubject);

        using var vm = CreateViewModelWithSettings(settingsMock.Object);
        DrainUiThread();

        var connItem0 = vm.ConnectionPresetsMenu.Items[0].Should().BeOfType<NativeMenuItem>().Subject;
        var connItem1 = vm.ConnectionPresetsMenu.Items[1].Should().BeOfType<NativeMenuItem>().Subject;
        connItem0.IsChecked.Should().BeTrue();
        connItem1.IsChecked.Should().BeFalse();

        // Click inactive Connection preset item
        ((INativeMenuItemExporterEventsImplBridge)connItem1).RaiseClicked();
        DrainUiThread();

        settingsSubject.Value.ActiveConnectionPresetId.Should().Be(initial.ConnectionPresets[1].Id);
        connItem0.IsChecked.Should().BeFalse();
        connItem1.IsChecked.Should().BeTrue();

        // Simulate native GTK/DBusMenu clearing IsChecked when user clicks already-active item
        connItem1.IsChecked = false;
        ((INativeMenuItemExporterEventsImplBridge)connItem1).RaiseClicked();
        DrainUiThread();

        settingsSubject.Value.ActiveConnectionPresetId.Should().Be(initial.ConnectionPresets[1].Id);
        connItem1.IsChecked.Should().BeTrue();
        connItem0.IsChecked.Should().BeFalse();

        // Same check for Post-Processing radio items (offset by 2 for checkbox + separator)
        var ppItem0 = vm.PostProcessingPresetsMenu.Items[2].Should().BeOfType<NativeMenuItem>().Subject;
        var ppItem1 = vm.PostProcessingPresetsMenu.Items[3].Should().BeOfType<NativeMenuItem>().Subject;
        ppItem0.IsChecked.Should().BeTrue();
        ppItem1.IsChecked.Should().BeFalse();

        ((INativeMenuItemExporterEventsImplBridge)ppItem1).RaiseClicked();
        DrainUiThread();

        settingsSubject.Value.ActivePostProcessingPresetId.Should().Be(initial.PostProcessingPresets[1].Id);
        ppItem0.IsChecked.Should().BeFalse();
        ppItem1.IsChecked.Should().BeTrue();

        ppItem1.IsChecked = false;
        ((INativeMenuItemExporterEventsImplBridge)ppItem1).RaiseClicked();
        DrainUiThread();

        ppItem1.IsChecked.Should().BeTrue();
        ppItem0.IsChecked.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Should_Not_Rebuild_Tray_NativeMenu_Items_When_Non_Name_Settings_Change()
    {
        var initial = CreatePresetSettings(postProcessingEnabled: true);
        using var settingsSubject = new BehaviorSubject<AppSettings>(initial);
        var settingsMock = CreateSettingsMock(settingsSubject);

        using var vm = CreateViewModelWithSettings(settingsMock.Object);
        DrainUiThread();

        var firstConnItem = vm.ConnectionPresetsMenu.Items[0];
        var secondConnItem = vm.ConnectionPresetsMenu.Items[1];
        var firstPpItem = vm.PostProcessingPresetsMenu.Items[2];
        var secondPpItem = vm.PostProcessingPresetsMenu.Items[3];

        // Emit updated AppSettings where Prompt, Model, and PostProcessingPrompt changed, but preset IDs/Names did not
        var updatedConn0 = initial.ConnectionPresets[0] with
        {
            Model = "whisper-large-v3-turbo",
            Prompt = "Updated recognition prompt"
        };
        var updatedPp0 = initial.PostProcessingPresets[0] with
        {
            PostProcessingModelName = "gpt-4o",
            PostProcessingPrompt = "Updated post-processing prompt"
        };
        settingsSubject.OnNext(initial with
        {
            Model = updatedConn0.Model,
            Prompt = updatedConn0.Prompt,
            ConnectionPresets = new EquatableList<ConnectionPreset>(new[] { updatedConn0, initial.ConnectionPresets[1] }),
            PostProcessingModelName = updatedPp0.PostProcessingModelName,
            PostProcessingPrompt = updatedPp0.PostProcessingPrompt,
            PostProcessingPresets = new EquatableList<PostProcessingPreset>(new[] { updatedPp0, initial.PostProcessingPresets[1] })
        });
        DrainUiThread();

        ReferenceEquals(vm.ConnectionPresetsMenu.Items[0], firstConnItem).Should().BeTrue();
        ReferenceEquals(vm.ConnectionPresetsMenu.Items[1], secondConnItem).Should().BeTrue();
        ReferenceEquals(vm.PostProcessingPresetsMenu.Items[2], firstPpItem).Should().BeTrue();
        ReferenceEquals(vm.PostProcessingPresetsMenu.Items[3], secondPpItem).Should().BeTrue();
    }

    private ApplicationViewModel CreateViewModelWithSettings(ISettingsService settingsService)
    {
        var logger = new LoggerConfiguration()
            .MinimumLevel.Fatal()
            .CreateLogger();

        return new ApplicationViewModel(
            _lifetimeMock.Object,
            logger,
            _mainWindowViewModel,
            _recordingTogglerMock.Object,
            _pipelineControllerMock.Object,
            _stateObservableFactoryMock.Object,
            _clipboardServiceMock.Object,
            _globalHotkeyServiceMock.Object,
            _logBufferServiceMock.Object,
            settingsService);
    }

    private static AppSettings CreatePresetSettings(
        string connName1 = "Local",
        string ppName1 = "Cleanup",
        bool postProcessingEnabled = false)
    {
        var conn1 = new ConnectionPreset { Id = "conn-1", Name = connName1, Model = "whisper-1" };
        var conn2 = new ConnectionPreset { Id = "conn-2", Name = "Groq", Model = "whisper-large-v3" };
        var pp1 = new PostProcessingPreset { Id = "pp-1", Name = ppName1, PostProcessingModelName = "llama3.2" };
        var pp2 = new PostProcessingPreset { Id = "pp-2", Name = "Translate", PostProcessingModelName = "gpt-4o-mini" };

        return new AppSettings
        {
            ConnectionPresets = new EquatableList<ConnectionPreset>(new[] { conn1, conn2 }),
            ActiveConnectionPresetId = conn1.Id,
            Model = conn1.Model,
            PostProcessingEnabled = postProcessingEnabled,
            PostProcessingPresets = new EquatableList<PostProcessingPreset>(new[] { pp1, pp2 }),
            ActivePostProcessingPresetId = pp1.Id,
            PostProcessingModelName = pp1.PostProcessingModelName
        };
    }

    private static Mock<ISettingsService> CreateSettingsMock(BehaviorSubject<AppSettings> subject)
    {
        var mock = new Mock<ISettingsService>();
        mock.SetupGet(s => s.Settings).Returns(subject);
        mock.SetupGet(s => s.CurrentSettings).Returns(() => subject.Value);
        mock.SetupGet(s => s.PostProcessingEnabled).Returns(() => subject.Value.PostProcessingEnabled);
        mock.SetupSet(s => s.PostProcessingEnabled = It.IsAny<bool>())
            .Callback<bool>(val =>
            {
                if (subject.Value.PostProcessingEnabled != val)
                {
                    subject.OnNext(subject.Value with { PostProcessingEnabled = val });
                }
            });
        mock.Setup(s => s.SelectConnectionPreset(It.IsAny<string>()))
            .Returns<string>(id =>
            {
                var current = subject.Value;
                if (current.ActiveConnectionPresetId == id) return false;
                var target = current.ConnectionPresets.FirstOrDefault(p => p.Id == id);
                if (target is null) return false;
                subject.OnNext(current with
                {
                    ActiveConnectionPresetId = target.Id,
                    ServerAddress = target.ServerAddress,
                    ApiKey = target.ApiKey,
                    Model = target.Model,
                    Language = target.Language,
                    Prompt = target.Prompt,
                    UseJsonTranscriptionResponse = target.UseJsonTranscriptionResponse
                });
                return true;
            });
        mock.Setup(s => s.SelectPostProcessingPreset(It.IsAny<string>()))
            .Returns<string>(id =>
            {
                var current = subject.Value;
                if (current.ActivePostProcessingPresetId == id) return false;
                var target = current.PostProcessingPresets.FirstOrDefault(p => p.Id == id);
                if (target is null) return false;
                subject.OnNext(current with
                {
                    ActivePostProcessingPresetId = target.Id,
                    PostProcessingApiUrl = target.PostProcessingApiUrl,
                    PostProcessingModelName = target.PostProcessingModelName,
                    PostProcessingApiKey = target.PostProcessingApiKey,
                    PostProcessingPrompt = target.PostProcessingPrompt,
                    DatasetSavingEnabled = target.DatasetSavingEnabled,
                    DatasetFilePath = target.DatasetFilePath
                });
                return true;
            });
        return mock;
    }
}
