namespace CloudControl.Core.Models;

public sealed record MicDspSettings(
    bool RnNoiseEnabled = false,
    string? RnnoiseChunkData = null,
    bool HighPassEnabled = false,
    double HighPassHz = 90.0,
    double LowGainDb = 0.0,
    double MidGainDb = 0.0,
    double HighGainDb = 0.0,
    double GainDb = 0.0)
{
    public const double DefaultHighPassHz = 90.0;
    public const double LowBandFrequencyHz = 120.0;
    public const double MidBandFrequencyHz = 1000.0;
    public const double HighBandFrequencyHz = 6000.0;

    public static MicDspSettings Default { get; } = new();
}
