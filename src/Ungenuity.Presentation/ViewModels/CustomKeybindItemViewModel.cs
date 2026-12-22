using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class CustomKeybindItemViewModel : ObservableObject
{
    public const string CapturePromptText = "Press key or mouse button... (Esc to cancel)";
    public const string UnboundDisplayText = "Unbound";
    public const string BareTypingKeyHintText = "Also triggers while typing — toggle Custom Keybinds off when not gaming";

    private readonly Func<CustomKeybindItemViewModel, Task> _onRecordOrCancel;
    private readonly Action<CustomKeybindItemViewModel> _onClear;
    private readonly Func<bool> _canEdit;

    public CustomKeybindItemViewModel(
        ShortcutAction action,
        string title,
        string description,
        Func<CustomKeybindItemViewModel, Task> onRecordOrCancel,
        Action<CustomKeybindItemViewModel> onClear,
        Func<bool> canEdit)
    {
        Action = action;
        ActivationMode = action.GetActivationMode();
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _onRecordOrCancel = onRecordOrCancel ?? throw new ArgumentNullException(nameof(onRecordOrCancel));
        _onClear = onClear ?? throw new ArgumentNullException(nameof(onClear));
        _canEdit = canEdit ?? throw new ArgumentNullException(nameof(canEdit));

        StartOrCancelCaptureCommand = new AsyncRelayCommand(
            () => _onRecordOrCancel(this),
            () => IsCapturing || _canEdit(),
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        ClearBindingCommand = new RelayCommand(
            () => _onClear(this),
            () => CanClear);
    }

    public ShortcutAction Action { get; }

    public ShortcutActivationMode ActivationMode { get; }

    public string Title { get; }

    public string Description { get; }

    public bool IsHoldMode => ActivationMode == ShortcutActivationMode.Hold;

    public string ModeBadge => IsHoldMode ? "HOLD" : "TOGGLE";

    [ObservableProperty]
    public partial ShortcutTrigger? Trigger { get; set; }

    [ObservableProperty]
    public partial bool IsCapturing { get; set; }

    [ObservableProperty]
    public partial bool HasConflict { get; set; }

    [ObservableProperty]
    public partial string ConflictMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCapabilityNote { get; set; }

    [ObservableProperty]
    public partial string CapabilityNote { get; set; } = string.Empty;

    public bool HasBinding => Trigger is not null;

    public bool IsUnbound => !IsCapturing && Trigger is null;

    public string TriggerDisplay => IsCapturing
        ? CapturePromptText
        : Trigger?.ToDisplayString() ?? UnboundDisplayText;

    public string RecordButtonLabel => IsCapturing ? "Cancel" : "Record";

    public bool ShowBareTypingKeyHint => !IsCapturing && Trigger?.IsBareTypingKey == true;

    public string BareTypingKeyHint => BareTypingKeyHintText;

    public bool CanClear => Trigger is not null && !IsCapturing && _canEdit();

    public bool HasInlineNotice => HasConflict || ShowBareTypingKeyHint || HasCapabilityNote;

    public IAsyncRelayCommand StartOrCancelCaptureCommand { get; }

    public IRelayCommand ClearBindingCommand { get; }

    partial void OnTriggerChanged(ShortcutTrigger? value)
    {
        OnPropertyChanged(nameof(HasBinding));
        OnPropertyChanged(nameof(IsUnbound));
        OnPropertyChanged(nameof(TriggerDisplay));
        OnPropertyChanged(nameof(ShowBareTypingKeyHint));
        OnPropertyChanged(nameof(HasInlineNotice));
        NotifyCommandStates();
    }

    partial void OnIsCapturingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsUnbound));
        OnPropertyChanged(nameof(TriggerDisplay));
        OnPropertyChanged(nameof(RecordButtonLabel));
        OnPropertyChanged(nameof(ShowBareTypingKeyHint));
        OnPropertyChanged(nameof(HasInlineNotice));
        NotifyCommandStates();
    }

    partial void OnHasConflictChanged(bool value) =>
        OnPropertyChanged(nameof(HasInlineNotice));

    partial void OnHasCapabilityNoteChanged(bool value) =>
        OnPropertyChanged(nameof(HasInlineNotice));

    internal void NotifyCommandStates()
    {
        OnPropertyChanged(nameof(CanClear));
        StartOrCancelCaptureCommand.NotifyCanExecuteChanged();
        ClearBindingCommand.NotifyCanExecuteChanged();
    }
}
