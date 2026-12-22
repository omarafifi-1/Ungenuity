using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ungenuity.Core.Models.Shortcuts;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class CustomKeybindsViewModel : ObservableObject, IDisposable
{
    private const string SidetoneCapabilityNoteText =
        "Current headset does not support sidetone toggle (saved binding is preserved).";

    private readonly ShortcutDispatcher _shortcuts;
    private readonly DeviceDiagnosticsViewModel _deviceDiagnostics;
    private readonly IUiDispatcher _dispatcher;
    private readonly Lock _captureGate = new();
    private readonly Dictionary<ShortcutAction, CustomKeybindItemViewModel> _itemsByAction;

    private CancellationTokenSource? _activeCaptureCts;
    private CustomKeybindItemViewModel? _activeCaptureItem;
    private bool _disposed;

    public CustomKeybindsViewModel(
        ShortcutDispatcher shortcuts,
        DeviceDiagnosticsViewModel deviceDiagnostics,
        IUiDispatcher dispatcher)
    {
        _shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
        _deviceDiagnostics = deviceDiagnostics ?? throw new ArgumentNullException(nameof(deviceDiagnostics));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        Items =
        [
            new CustomKeybindItemViewModel(
                ShortcutAction.ToggleMicMute,
                "Mic Mute",
                "Toggle microphone mute on or off.",
                StartOrCancelCaptureAsync,
                ClearBinding,
                () => AreBindingsEditable),
            new CustomKeybindItemViewModel(
                ShortcutAction.PushToMuteMic,
                "Push-to-Mute Mic",
                "Mute the microphone while held down.",
                StartOrCancelCaptureAsync,
                ClearBinding,
                () => AreBindingsEditable),
            new CustomKeybindItemViewModel(
                ShortcutAction.ToggleSidetone,
                "Sidetone",
                "Toggle headset sidetone monitoring on or off.",
                StartOrCancelCaptureAsync,
                ClearBinding,
                () => AreBindingsEditable),
            new CustomKeybindItemViewModel(
                ShortcutAction.ToggleEqBypass,
                "Playback EQ Bypass",
                "Bypass or re-enable playback equalization.",
                StartOrCancelCaptureAsync,
                ClearBinding,
                () => AreBindingsEditable),
            new CustomKeybindItemViewModel(
                ShortcutAction.ToggleRnNoise,
                "Mic RNNoise",
                "Toggle AI microphone noise suppression.",
                StartOrCancelCaptureAsync,
                ClearBinding,
                () => AreBindingsEditable),
            new CustomKeybindItemViewModel(
                ShortcutAction.ToggleSpatialAudio,
                "Spatial Audio",
                "Toggle between Spatial Audio and Stereo Off.",
                StartOrCancelCaptureAsync,
                ClearBinding,
                () => AreBindingsEditable),
        ];

        _itemsByAction = Items.ToDictionary(item => item.Action);

        _shortcuts.SettingsChanged += OnShortcutsSettingsChanged;
        _deviceDiagnostics.PropertyChanged += OnDeviceDiagnosticsPropertyChanged;

        SyncFromDispatcher();
        UpdateCapabilityNotes();
    }

    public IReadOnlyList<CustomKeybindItemViewModel> Items { get; }

    public bool IsShortcutsSupported => _shortcuts.IsSupported;

    public bool IsShortcutsEnabled
    {
        get => _shortcuts.IsEnabled;
        set
        {
            if (_disposed)
            {
                return;
            }

            if (!value)
            {
                CancelActiveCapture();
            }

            if (_shortcuts.IsEnabled != value)
            {
                _shortcuts.SetEnabled(value);
            }
        }
    }

    public bool IsAudioCuesEnabled
    {
        get => _shortcuts.AudioCuesEnabled;
        set
        {
            if (_disposed)
            {
                return;
            }

            if (_shortcuts.AudioCuesEnabled != value)
            {
                _shortcuts.SetAudioCuesEnabled(value);
            }
        }
    }

    public bool AreBindingsEditable => IsShortcutsSupported && IsShortcutsEnabled;

    [ObservableProperty]
    public partial bool IsAnyCapturing { get; set; }

    public void CancelActiveCapture()
    {
        CancellationTokenSource? ctsToCancel;
        CustomKeybindItemViewModel? itemToReset;

        lock (_captureGate)
        {
            ctsToCancel = _activeCaptureCts;
            itemToReset = _activeCaptureItem;
            _activeCaptureCts = null;
            _activeCaptureItem = null;
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Capture task already disposed the token source.
            }
        }

        if (itemToReset is not null)
        {
            ApplyOnUi(() =>
            {
                itemToReset.IsCapturing = false;
                itemToReset.NotifyCommandStates();
                IsAnyCapturing = false;
            });
        }
    }

    private async Task StartOrCancelCaptureAsync(CustomKeybindItemViewModel item)
    {
        if (_disposed)
        {
            return;
        }

        bool isSameRowActive;
        lock (_captureGate)
        {
            isSameRowActive = ReferenceEquals(_activeCaptureItem, item);
        }

        if (isSameRowActive)
        {
            CancelActiveCapture();
            return;
        }

        if (!AreBindingsEditable)
        {
            return;
        }

        CancelActiveCapture();

        var cts = new CancellationTokenSource();
        lock (_captureGate)
        {
            if (_disposed || !AreBindingsEditable)
            {
                cts.Dispose();
                return;
            }

            _activeCaptureCts = cts;
            _activeCaptureItem = item;
        }

        ApplyOnUi(() =>
        {
            item.IsCapturing = true;
            item.NotifyCommandStates();
            IsAnyCapturing = true;
        });

        ShortcutTrigger? captured = null;
        try
        {
            captured = await _shortcuts.CaptureNextTriggerAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            captured = null;
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("ShortcutCapture", ex);
            captured = null;
        }

        bool wasCurrent = false;
        lock (_captureGate)
        {
            if (ReferenceEquals(_activeCaptureCts, cts))
            {
                _activeCaptureCts = null;
                _activeCaptureItem = null;
                wasCurrent = true;
            }
        }

        try
        {
            if (!wasCurrent)
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                item.IsCapturing = false;
                item.NotifyCommandStates();
                IsAnyCapturing = false;

                if (_disposed || captured is not { IsValid: true } || !AreBindingsEditable)
                {
                    return;
                }

                item.Trigger = captured;
                CommitBindings();
            }).ConfigureAwait(false);
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void ClearBinding(CustomKeybindItemViewModel item)
    {
        if (_disposed || !AreBindingsEditable)
        {
            return;
        }

        bool isSameRowActive;
        lock (_captureGate)
        {
            isSameRowActive = ReferenceEquals(_activeCaptureItem, item);
        }

        if (isSameRowActive)
        {
            CancelActiveCapture();
        }

        if (item.Trigger is null)
        {
            return;
        }

        item.Trigger = null;
        CommitBindings();
    }

    private void CommitBindings()
    {
        var updatedBindings = new List<ShortcutBinding>(Items.Count);
        foreach (CustomKeybindItemViewModel row in Items)
        {
            if (row.Trigger is { IsValid: true } trigger)
            {
                updatedBindings.Add(new ShortcutBinding(row.Action, trigger, IsEnabled: true));
            }
        }

        _shortcuts.UpdateBindings(updatedBindings);
    }

    private void OnShortcutsSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ApplyOnUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (!_shortcuts.IsEnabled)
            {
                CancelActiveCapture();
            }

            SyncFromDispatcher();
        });
    }

    private void OnDeviceDiagnosticsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName is null or "" or nameof(DeviceDiagnosticsViewModel.Capabilities) or nameof(DeviceDiagnosticsViewModel.SupportsSidetoneToggle))
        {
            ApplyOnUi(UpdateCapabilityNotes);
        }
    }

    private void SyncFromDispatcher()
    {
        IReadOnlyList<ShortcutBinding> bindings = _shortcuts.Bindings;
        foreach (CustomKeybindItemViewModel item in Items)
        {
            ShortcutBinding? match = bindings.FirstOrDefault(b => b.Action == item.Action && b.IsEnabled);
            item.Trigger = match?.Trigger;
        }

        RecomputeConflicts();

        OnPropertyChanged(nameof(IsShortcutsSupported));
        OnPropertyChanged(nameof(IsShortcutsEnabled));
        OnPropertyChanged(nameof(IsAudioCuesEnabled));
        OnPropertyChanged(nameof(AreBindingsEditable));

        foreach (CustomKeybindItemViewModel item in Items)
        {
            item.NotifyCommandStates();
        }
    }

    private void RecomputeConflicts()
    {
        foreach (CustomKeybindItemViewModel item in Items)
        {
            if (item.Trigger is null)
            {
                item.HasConflict = false;
                item.ConflictMessage = string.Empty;
                continue;
            }

            string[] conflictingTitles = Items
                .Where(other => !ReferenceEquals(other, item) && other.Trigger == item.Trigger)
                .Select(other => other.Title)
                .ToArray();

            if (conflictingTitles.Length > 0)
            {
                item.HasConflict = true;
                item.ConflictMessage = $"Conflicts with {string.Join(", ", conflictingTitles)}";
            }
            else
            {
                item.HasConflict = false;
                item.ConflictMessage = string.Empty;
            }
        }
    }

    private void UpdateCapabilityNotes()
    {
        if (_itemsByAction.TryGetValue(ShortcutAction.ToggleSidetone, out CustomKeybindItemViewModel? sidetoneItem))
        {
            bool unsupported = !_deviceDiagnostics.SupportsSidetoneToggle;
            sidetoneItem.HasCapabilityNote = unsupported;
            sidetoneItem.CapabilityNote = unsupported ? SidetoneCapabilityNoteText : string.Empty;
        }
    }

    private void ApplyOnUi(Action action) => _dispatcher.Invoke(action);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelActiveCapture();
        _shortcuts.SettingsChanged -= OnShortcutsSettingsChanged;
        _deviceDiagnostics.PropertyChanged -= OnDeviceDiagnosticsPropertyChanged;
    }
}
