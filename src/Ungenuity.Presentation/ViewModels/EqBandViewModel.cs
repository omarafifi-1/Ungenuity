using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class EqBandViewModel : ObservableObject
{
    private bool _suppressChangeNotifications;

    public EqBandViewModel(double frequencyHz, double initialGainDb = 0.0)
    {
        FrequencyHz = frequencyHz;
        FrequencyLabel = frequencyHz >= 1000.0
            ? string.Create(CultureInfo.InvariantCulture, $"{frequencyHz / 1000.0:0.#} kHz")
            : string.Create(CultureInfo.InvariantCulture, $"{frequencyHz:0} Hz");
        ShortFrequencyLabel = frequencyHz >= 1000.0
            ? string.Create(CultureInfo.InvariantCulture, $"{frequencyHz / 1000.0:0.#}k")
            : string.Create(CultureInfo.InvariantCulture, $"{frequencyHz:0}");
        GainDb = Math.Clamp(initialGainDb, -12.0, 12.0);
    }

    public double FrequencyHz { get; }

    public string FrequencyLabel { get; }

    public string ShortFrequencyLabel { get; }

    [ObservableProperty]
    public partial double GainDb { get; set; }

    public string GainLabel =>
        string.Create(CultureInfo.InvariantCulture, $"{(GainDb >= 0.0 ? "+" : string.Empty)}{GainDb:0.0} dB");

    public event EventHandler? GainChanged;

    public void SetGainSilently(double gainDb)
    {
        _suppressChangeNotifications = true;
        try
        {
            GainDb = Math.Clamp(gainDb, -12.0, 12.0);
        }
        finally
        {
            _suppressChangeNotifications = false;
        }
    }

    partial void OnGainDbChanged(double value)
    {
        double clamped = Math.Clamp(value, -12.0, 12.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            GainDb = clamped;
            return;
        }

        OnPropertyChanged(nameof(GainLabel));

        if (!_suppressChangeNotifications)
        {
            GainChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
