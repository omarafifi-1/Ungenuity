using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class SpatialAudioViewModel : ObservableObject
{
    private readonly IFileDialogService _fileDialogService;
    private bool _suppressChangeNotification;

    public SpatialAudioViewModel(IFileDialogService fileDialogService)
    {
        _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
    }

    public Func<SpatialMode, string?, Task>? SpatialSettingsChanged { get; set; }

    [ObservableProperty]
    public partial SpatialMode SelectedMode { get; set; }

    [ObservableProperty]
    public partial string? HeSuViWavPath { get; set; }

    [ObservableProperty]
    public partial bool HasStatusMessage { get; set; }

    [ObservableProperty]
    public partial string StatusTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsStatusError { get; set; }

    public bool IsOffSelected => SelectedMode == SpatialMode.Off;
    public bool IsDtsSelected => SelectedMode == SpatialMode.DtsHeadphoneX;
    public bool IsWindowsSonicSelected => SelectedMode == SpatialMode.WindowsSonic;
    public bool IsHeSuViSelected => SelectedMode == SpatialMode.HeSuVi;

    public void LoadFromProfile(SpatialMode mode, string? heSuViWavPath)
    {
        _suppressChangeNotification = true;
        try
        {
            SelectedMode = mode;
            HeSuViWavPath = string.IsNullOrWhiteSpace(heSuViWavPath) ? null : heSuViWavPath.Trim();
            NotifyModeFlags();
        }
        finally
        {
            _suppressChangeNotification = false;
        }
    }

    public void UpdateFromSwitchResult(SpatialSwitchResult? result)
    {
        if (result is null)
        {
            HasStatusMessage = false;
            StatusTitle = string.Empty;
            StatusMessage = string.Empty;
            IsStatusError = false;
            return;
        }

        if (!result.Succeeded)
        {
            HasStatusMessage = true;
            IsStatusError = true;
            StatusTitle = $"Spatial Audio Warning ({FormatModeName(result.RequestedMode)})";
            StatusMessage = result.ErrorMessage ?? "Unable to switch Windows Spatial Sound mode.";
            return;
        }

        HasStatusMessage = true;
        IsStatusError = false;
        StatusTitle = "Spatial Audio Active";
        StatusMessage = result.RequestedMode == SpatialMode.HeSuVi
            ? string.IsNullOrWhiteSpace(HeSuViWavPath)
                ? "Windows Spatial Sound set to Off; select a HeSuVi .wav file to enable HRTF convolution."
                : $"HeSuVi HRTF convolution active: {HeSuViWavPath}"
            : $"Spatial mode switched to {FormatModeName(result.RequestedMode)}.";
    }

    [RelayCommand]
    private async Task SelectModeAsync(SpatialMode mode)
    {
        if (SelectedMode == mode)
        {
            return;
        }

        SelectedMode = mode;
        if (SpatialSettingsChanged is not null)
        {
            await SpatialSettingsChanged(SelectedMode, NormalizedWavPath()).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task BrowseHeSuViWavAsync()
    {
        string? initialDir = !string.IsNullOrWhiteSpace(HeSuViWavPath)
            ? Path.GetDirectoryName(HeSuViWavPath)
            : null;

        string? selected = await _fileDialogService.PickWavFileAsync(initialDir).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        _suppressChangeNotification = true;
        try
        {
            HeSuViWavPath = selected.Trim();
            SelectedMode = SpatialMode.HeSuVi;
            NotifyModeFlags();
        }
        finally
        {
            _suppressChangeNotification = false;
        }

        if (SpatialSettingsChanged is not null)
        {
            await SpatialSettingsChanged(SelectedMode, NormalizedWavPath()).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task ClearHeSuViWavAsync()
    {
        if (string.IsNullOrWhiteSpace(HeSuViWavPath))
        {
            return;
        }

        HeSuViWavPath = null;
        if (SpatialSettingsChanged is not null && SelectedMode == SpatialMode.HeSuVi)
        {
            await SpatialSettingsChanged(SelectedMode, null).ConfigureAwait(false);
        }
    }

    partial void OnSelectedModeChanged(SpatialMode value)
    {
        NotifyModeFlags();
        if (!_suppressChangeNotification)
        {
            // Mode changes invoked via UI commands invoke SpatialSettingsChanged directly;
            // property-bound updates still keep radio/card indicators consistent.
        }
    }

    partial void OnHeSuViWavPathChanged(string? value)
    {
        if (!_suppressChangeNotification && SelectedMode == SpatialMode.HeSuVi && SpatialSettingsChanged is not null)
        {
            _ = SpatialSettingsChanged(SelectedMode, NormalizedWavPath());
        }
    }

    private string? NormalizedWavPath() =>
        string.IsNullOrWhiteSpace(HeSuViWavPath) ? null : HeSuViWavPath.Trim();

    private void NotifyModeFlags()
    {
        OnPropertyChanged(nameof(IsOffSelected));
        OnPropertyChanged(nameof(IsDtsSelected));
        OnPropertyChanged(nameof(IsWindowsSonicSelected));
        OnPropertyChanged(nameof(IsHeSuViSelected));
    }

    private static string FormatModeName(SpatialMode mode) => mode switch
    {
        SpatialMode.Off => "Off",
        SpatialMode.DtsHeadphoneX => "DTS Headphone:X",
        SpatialMode.WindowsSonic => "Windows Sonic",
        SpatialMode.HeSuVi => "HeSuVi (Custom HRTF)",
        _ => mode.ToString(),
    };
}
