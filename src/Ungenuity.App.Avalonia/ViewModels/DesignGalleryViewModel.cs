using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia.ViewModels;

/// <summary>
/// ViewModel driving the visual Design Gallery showcase using strictly real Ungenuity features
/// (Master Volume, Spatial Audio Mode, Sidetone 0..5, Mic EQ -6..+6 dB, Battery, Equalizer APO, 10-Band EQ).
/// </summary>
public sealed partial class DesignGalleryViewModel : ObservableObject
{
    private static readonly double[] CompetitiveFpsGainsDb =
    [
        -3.0, -2.5, -1.5, 0.0, 0.5, 1.5, 3.5, 5.0, 4.0, 2.0,
    ];

    public DesignGalleryViewModel()
    {
        ActiveEqBands = new ObservableCollection<EqBandViewModel>(
            EqProfile.DefaultBandFrequenciesHz.Select((freq, index) =>
                new EqBandViewModel(freq, CompetitiveFpsGainsDb[index])));

        BypassedEqBands = new ObservableCollection<EqBandViewModel>(
            EqProfile.DefaultBandFrequenciesHz.Select((freq, index) =>
                new EqBandViewModel(freq, CompetitiveFpsGainsDb[index])));

        MasterVolumePercent = 72;
        SidetoneStep = 3;
        MicLowGainDb = 3.0;
        MicHighGainDb = -2.5;
        SelectedSpatialIndex = 1; // DTS Headphone:X
        IsHardwareEqEnabled = true;
        IsRnNoiseEnabled = false;
    }

    public string ActiveHeadsetName => "HyperX Cloud III S Wireless";
    public string ActiveProfileName => "Competitive FPS";
    public string BatteryReadout => "88%";
    public string ApoStatusLabel => "Equalizer APO Active";
    public string MicMutedLabel => "Mic Hardware Muted";
    public string FirmwareBadge => "USB HID · 48 kHz";

    public ObservableCollection<EqBandViewModel> ActiveEqBands { get; }

    public ObservableCollection<EqBandViewModel> BypassedEqBands { get; }

    [ObservableProperty]
    public partial double MasterVolumePercent { get; set; }

    [ObservableProperty]
    public partial int SelectedSpatialIndex { get; set; }

    [ObservableProperty]
    public partial double SidetoneStep { get; set; }

    [ObservableProperty]
    public partial double MicLowGainDb { get; set; }

    [ObservableProperty]
    public partial double MicHighGainDb { get; set; }

    [ObservableProperty]
    public partial bool IsHardwareEqEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsRnNoiseEnabled { get; set; }

    public string SidetoneStepDisplay
    {
        get
        {
            int uiPercent = (int)Math.Round(Math.Clamp(SidetoneStep, 0, 5) * 20.0);
            return SidetoneCurveMapper.FormatDbFromUiPercent(uiPercent, SidetoneGainRange.DiscreteSteps0To5);
        }
    }

    public string MicLowGainDisplay =>
        string.Create(CultureInfo.InvariantCulture, $"{(MicLowGainDb >= 0 ? "+" : string.Empty)}{MicLowGainDb:0.0} dB");

    public string MicHighGainDisplay =>
        string.Create(CultureInfo.InvariantCulture, $"{(MicHighGainDb >= 0 ? "+" : string.Empty)}{MicHighGainDb:0.0} dB");

    partial void OnSidetoneStepChanged(double value) => OnPropertyChanged(nameof(SidetoneStepDisplay));

    partial void OnMicLowGainDbChanged(double value) => OnPropertyChanged(nameof(MicLowGainDisplay));

    partial void OnMicHighGainDbChanged(double value) => OnPropertyChanged(nameof(MicHighGainDisplay));
}
