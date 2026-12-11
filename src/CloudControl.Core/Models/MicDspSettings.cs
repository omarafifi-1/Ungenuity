namespace CloudControl.Core.Models;

public sealed record MicDspSettings(
    bool RnNoiseEnabled,
    double VadThreshold,
    double HighPassHz,
    double GainDb)
{
    public static MicDspSettings Default { get; } =
        new(RnNoiseEnabled: false, VadThreshold: 0.5, HighPassHz: 80.0, GainDb: 0.0);
}
