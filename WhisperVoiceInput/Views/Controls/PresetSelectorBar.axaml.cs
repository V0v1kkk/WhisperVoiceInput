using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ReactiveUI;
using WhisperVoiceInput.ViewModels;

namespace WhisperVoiceInput.Views.Controls;

public partial class PresetSelectorBar : UserControl
{
    private IDisposable? _modeSubscription;
    private bool _isAttached;

    public PresetSelectorBar()
    {
        InitializeComponent();
        RenameTextBox.AddHandler(KeyDownEvent, OnRenameTextBoxKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnControlKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        SubscribeToModeChanges();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_isAttached)
        {
            SubscribeToModeChanges();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        _modeSubscription?.Dispose();
        _modeSubscription = null;

        if (DataContext is PresetBarViewModel vm)
        {
            vm.ResetTransientModeOnWindowClose();
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void SubscribeToModeChanges()
    {
        _modeSubscription?.Dispose();
        _modeSubscription = null;

        if (DataContext is not PresetBarViewModel vm)
        {
            return;
        }

        _modeSubscription = vm.WhenAnyValue(x => x.IsRenameMode)
            .Subscribe(isRename =>
            {
                if (isRename)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_isAttached && RenameTextBox.IsVisible)
                        {
                            RenameTextBox.Focus();
                            RenameTextBox.SelectAll();
                        }
                    }, DispatcherPriority.Loaded);
                }
            });
    }

    private void OnRenameTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not PresetBarViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (((ICommand)vm.ConfirmRenameCommand).CanExecute(null))
            {
                vm.ConfirmRenameCommand.Execute().Subscribe();
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelRenameCommand.Execute().Subscribe();
            e.Handled = true;
        }
    }

    private void OnControlKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is PresetBarViewModel vm && vm.IsConfirmDeleteMode)
        {
            vm.CancelDeleteCommand.Execute().Subscribe();
            e.Handled = true;
        }
    }
}
