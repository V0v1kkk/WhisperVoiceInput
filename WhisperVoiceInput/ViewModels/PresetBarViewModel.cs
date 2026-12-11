using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Threading;
using ReactiveUI;
using WhisperVoiceInput.Models;
using WhisperVoiceInput.Services;

namespace WhisperVoiceInput.ViewModels;

public enum PresetBarMode
{
    Browse,
    Rename,
    ConfirmDelete
}

public sealed partial class PresetBarViewModel : ReactiveObject, IDisposable
{
    private readonly Func<(IReadOnlyList<PresetOption> Items, string ActiveId)> _getState;
    private readonly Func<string, bool> _onSelect;
    private readonly Func<PresetOption> _onCreate;
    private readonly Func<PresetOption> _onDuplicate;
    private readonly Func<string, string, bool> _onRename;
    private readonly Func<string, bool> _onDelete;
    private readonly IDisposable _stateSubscription;

    private PresetOption? _selectedPreset;
    private PresetBarMode _mode = PresetBarMode.Browse;
    private string _editNameInput = string.Empty;
    private bool _hasRenameError;
    private string _renameErrorMessage = string.Empty;
    private bool _canConfirmRename;
    private string? _editingPresetId;
    private string? _pendingCreatedPresetId;
    private string? _previousActiveIdBeforeCreate;
    private bool _isSyncing;
    private bool _disposed;

    public PresetBarViewModel(
        Func<(IReadOnlyList<PresetOption> Items, string ActiveId)> getState,
        IObservable<Unit> stateChanged,
        Func<string, bool> onSelect,
        Func<PresetOption> onCreate,
        Func<PresetOption> onDuplicate,
        Func<string, string, bool> onRename,
        Func<string, bool> onDelete)
    {
        _getState = getState ?? throw new ArgumentNullException(nameof(getState));
        _onSelect = onSelect ?? throw new ArgumentNullException(nameof(onSelect));
        _onCreate = onCreate ?? throw new ArgumentNullException(nameof(onCreate));
        _onDuplicate = onDuplicate ?? throw new ArgumentNullException(nameof(onDuplicate));
        _onRename = onRename ?? throw new ArgumentNullException(nameof(onRename));
        _onDelete = onDelete ?? throw new ArgumentNullException(nameof(onDelete));

        NewPresetCommand = ReactiveCommand.Create(StartNewPreset);
        CopyPresetCommand = ReactiveCommand.Create(StartCopyPreset);
        BeginRenameCommand = ReactiveCommand.Create(
            BeginRename,
            this.WhenAnyValue(x => x.SelectedPreset, (PresetOption? p) => p is not null));
        ConfirmRenameCommand = ReactiveCommand.Create(
            ConfirmRename,
            this.WhenAnyValue(x => x.CanConfirmRename));
        CancelRenameCommand = ReactiveCommand.Create(CancelRename);
        RequestDeleteCommand = ReactiveCommand.Create(
            RequestDelete,
            this.WhenAnyValue(x => x.CanDelete));
        ConfirmDeleteCommand = ReactiveCommand.Create(ConfirmDelete);
        CancelDeleteCommand = ReactiveCommand.Create(CancelDelete);

        SyncFromState();

        _stateSubscription = (stateChanged ?? Observable.Never<Unit>())
            .Subscribe(_ =>
            {
                if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(SyncFromState);
                }
                else
                {
                    SyncFromState();
                }
            });
    }

    public static PresetBarViewModel CreateDesignTime(string sampleName = "Default")
    {
        var sample = new PresetOption("design-default", sampleName);
        IReadOnlyList<PresetOption> items = new[] { sample };
        return new PresetBarViewModel(
            () => (items, sample.Id),
            Observable.Never<Unit>(),
            _ => true,
            () => sample,
            () => sample,
            (_, _) => true,
            _ => false);
    }

    public ObservableCollection<PresetOption> Presets { get; } = new();

    public PresetOption? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (_isSyncing)
            {
                this.RaiseAndSetIfChanged(ref _selectedPreset, value);
                return;
            }

            if (value is null)
            {
                if (_selectedPreset is not null)
                {
                    if (Application.Current is not null)
                    {
                        Dispatcher.UIThread.Post(() => this.RaisePropertyChanged(nameof(SelectedPreset)));
                    }
                    else
                    {
                        this.RaisePropertyChanged(nameof(SelectedPreset));
                    }
                }
                return;
            }

            if (Equals(_selectedPreset, value))
            {
                return;
            }

            _pendingCreatedPresetId = null;
            _previousActiveIdBeforeCreate = null;
            _editingPresetId = null;
            Mode = PresetBarMode.Browse;

            _selectedPreset = value;
            this.RaisePropertyChanged();

            if (!_onSelect(value.Id))
            {
                SyncFromState();
            }
        }
    }

    public PresetBarMode Mode
    {
        get => _mode;
        private set
        {
            if (_mode == value)
            {
                return;
            }

            _mode = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsBrowseMode));
            this.RaisePropertyChanged(nameof(IsRenameMode));
            this.RaisePropertyChanged(nameof(IsConfirmDeleteMode));
            this.RaisePropertyChanged(nameof(DeleteConfirmationText));
            UpdateRenameValidation();
        }
    }

    public bool IsBrowseMode => _mode == PresetBarMode.Browse;

    public bool IsRenameMode => _mode == PresetBarMode.Rename;

    public bool IsConfirmDeleteMode => _mode == PresetBarMode.ConfirmDelete;

    public bool CanDelete => Presets.Count > 1;

    public string EditNameInput
    {
        get => _editNameInput;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_editNameInput, next, StringComparison.Ordinal))
            {
                return;
            }

            _editNameInput = next;
            this.RaisePropertyChanged();
            UpdateRenameValidation();
        }
    }

    public bool HasRenameError
    {
        get => _hasRenameError;
        private set => this.RaiseAndSetIfChanged(ref _hasRenameError, value);
    }

    public string RenameErrorMessage
    {
        get => _renameErrorMessage;
        private set => this.RaiseAndSetIfChanged(ref _renameErrorMessage, value);
    }

    private bool CanConfirmRename
    {
        get => _canConfirmRename;
        set => this.RaiseAndSetIfChanged(ref _canConfirmRename, value);
    }

    public string DeleteConfirmationText => $"Delete \"{SelectedPreset?.Name}\"?";

    public ReactiveCommand<Unit, Unit> NewPresetCommand { get; }
    public ReactiveCommand<Unit, Unit> CopyPresetCommand { get; }
    public ReactiveCommand<Unit, Unit> BeginRenameCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmRenameCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelRenameCommand { get; }
    public ReactiveCommand<Unit, Unit> RequestDeleteCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmDeleteCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelDeleteCommand { get; }

    public void CommitPendingCreation()
    {
        _pendingCreatedPresetId = null;
        _previousActiveIdBeforeCreate = null;
    }

    public void ResetTransientModeOnWindowClose()
    {
        _pendingCreatedPresetId = null;
        _previousActiveIdBeforeCreate = null;
        _editingPresetId = null;
        Mode = PresetBarMode.Browse;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stateSubscription.Dispose();
        NewPresetCommand.Dispose();
        CopyPresetCommand.Dispose();
        BeginRenameCommand.Dispose();
        ConfirmRenameCommand.Dispose();
        CancelRenameCommand.Dispose();
        RequestDeleteCommand.Dispose();
        ConfirmDeleteCommand.Dispose();
        CancelDeleteCommand.Dispose();
    }

    private void SyncFromState()
    {
        if (_disposed)
        {
            return;
        }

        var (items, activeId) = _getState();
        var listChanged = !Presets.SequenceEqual(items);

        if (listChanged)
        {
            _isSyncing = true;
            try
            {
                SyncCollectionInPlace(items);
                var target = Presets.FirstOrDefault(p => string.Equals(p.Id, activeId, StringComparison.Ordinal))
                             ?? Presets.FirstOrDefault();
                _selectedPreset = target;
                this.RaisePropertyChanged(nameof(SelectedPreset));
            }
            finally
            {
                _isSyncing = false;
            }

            this.RaisePropertyChanged(nameof(CanDelete));
            this.RaisePropertyChanged(nameof(DeleteConfirmationText));
        }
        else if (!string.Equals(_selectedPreset?.Id, activeId, StringComparison.Ordinal))
        {
            var target = Presets.FirstOrDefault(p => string.Equals(p.Id, activeId, StringComparison.Ordinal))
                         ?? Presets.FirstOrDefault();
            if (!Equals(_selectedPreset, target))
            {
                _isSyncing = true;
                try
                {
                    _selectedPreset = target;
                    this.RaisePropertyChanged(nameof(SelectedPreset));
                }
                finally
                {
                    _isSyncing = false;
                }

                this.RaisePropertyChanged(nameof(DeleteConfirmationText));
            }
        }

        // External ActiveId switch (e.g., from System Tray) exits any open transient mode
        if (_mode != PresetBarMode.Browse && !string.Equals(activeId, _editingPresetId, StringComparison.Ordinal))
        {
            _pendingCreatedPresetId = null;
            _previousActiveIdBeforeCreate = null;
            _editingPresetId = null;
            Mode = PresetBarMode.Browse;
        }
        else if (_mode == PresetBarMode.Rename && listChanged)
        {
            UpdateRenameValidation();
        }
    }

    private void SyncCollectionInPlace(IReadOnlyList<PresetOption> items)
    {
        var common = Math.Min(Presets.Count, items.Count);
        for (var i = 0; i < common; i++)
        {
            if (!Equals(Presets[i], items[i]))
            {
                Presets[i] = items[i];
            }
        }

        while (Presets.Count > items.Count)
        {
            Presets.RemoveAt(Presets.Count - 1);
        }

        for (var i = common; i < items.Count; i++)
        {
            Presets.Add(items[i]);
        }
    }

    private void StartNewPreset()
    {
        var previousId = SelectedPreset?.Id;
        var created = _onCreate();
        SyncFromState();
        _pendingCreatedPresetId = created.Id;
        _previousActiveIdBeforeCreate = previousId;
        _editingPresetId = created.Id;
        EditNameInput = created.Name;
        Mode = PresetBarMode.Rename;
    }

    private void StartCopyPreset()
    {
        var previousId = SelectedPreset?.Id;
        var created = _onDuplicate();
        SyncFromState();
        _pendingCreatedPresetId = created.Id;
        _previousActiveIdBeforeCreate = previousId;
        _editingPresetId = created.Id;
        EditNameInput = created.Name;
        Mode = PresetBarMode.Rename;
    }

    private void BeginRename()
    {
        if (SelectedPreset is null)
        {
            return;
        }

        _pendingCreatedPresetId = null;
        _previousActiveIdBeforeCreate = null;
        _editingPresetId = SelectedPreset.Id;
        EditNameInput = SelectedPreset.Name;
        Mode = PresetBarMode.Rename;
    }

    private void ConfirmRename()
    {
        var targetId = _editingPresetId ?? SelectedPreset?.Id;
        if (string.IsNullOrEmpty(targetId))
        {
            return;
        }

        var sanitized = SettingsService.SanitizePresetName(EditNameInput);
        if (string.IsNullOrEmpty(sanitized))
        {
            UpdateRenameValidation();
            return;
        }

        var hasCollision = Presets.Any(p =>
            !string.Equals(p.Id, targetId, StringComparison.Ordinal) &&
            string.Equals(p.Name, sanitized, StringComparison.OrdinalIgnoreCase));
        if (hasCollision)
        {
            UpdateRenameValidation();
            return;
        }

        if (_onRename(targetId, sanitized))
        {
            _pendingCreatedPresetId = null;
            _previousActiveIdBeforeCreate = null;
            _editingPresetId = null;
            Mode = PresetBarMode.Browse;
            SyncFromState();
        }
    }

    private void CancelRename()
    {
        var pendingId = _pendingCreatedPresetId;
        var prevId = _previousActiveIdBeforeCreate;

        _pendingCreatedPresetId = null;
        _previousActiveIdBeforeCreate = null;
        _editingPresetId = null;
        Mode = PresetBarMode.Browse;

        if (pendingId is not null && Presets.Count > 1)
        {
            _onDelete(pendingId);
            if (prevId is not null)
            {
                _onSelect(prevId);
            }
            SyncFromState();
        }
    }

    private void RequestDelete()
    {
        if (SelectedPreset is null || !CanDelete)
        {
            return;
        }

        _pendingCreatedPresetId = null;
        _previousActiveIdBeforeCreate = null;
        _editingPresetId = SelectedPreset.Id;
        Mode = PresetBarMode.ConfirmDelete;
    }

    private void ConfirmDelete()
    {
        var targetId = _editingPresetId ?? SelectedPreset?.Id;
        _editingPresetId = null;
        Mode = PresetBarMode.Browse;

        if (!string.IsNullOrEmpty(targetId))
        {
            _onDelete(targetId);
            SyncFromState();
        }
    }

    private void CancelDelete()
    {
        _editingPresetId = null;
        Mode = PresetBarMode.Browse;
    }

    private void UpdateRenameValidation()
    {
        if (_mode != PresetBarMode.Rename)
        {
            HasRenameError = false;
            RenameErrorMessage = string.Empty;
            CanConfirmRename = false;
            return;
        }

        var sanitized = SettingsService.SanitizePresetName(EditNameInput);
        if (string.IsNullOrEmpty(sanitized))
        {
            HasRenameError = true;
            RenameErrorMessage = "Preset name cannot be empty";
            CanConfirmRename = false;
            return;
        }

        var hasCollision = Presets.Any(p =>
            !string.Equals(p.Id, _editingPresetId, StringComparison.Ordinal) &&
            string.Equals(p.Name, sanitized, StringComparison.OrdinalIgnoreCase));

        if (hasCollision)
        {
            HasRenameError = true;
            RenameErrorMessage = "A preset with this name already exists";
            CanConfirmRename = false;
            return;
        }

        HasRenameError = false;
        RenameErrorMessage = string.Empty;
        CanConfirmRename = true;
    }
}
