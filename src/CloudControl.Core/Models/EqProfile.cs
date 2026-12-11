namespace CloudControl.Core.Models;

public sealed record EqProfile(string Name, double PreampDb, IReadOnlyList<EqBand> Bands)
{
    public const int ExpectedBandCount = 10;

    public static IReadOnlyList<double> DefaultBandFrequenciesHz { get; } =
        [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    public static EqProfile CreateFlat(string name = "Flat") =>
        new(
            Name: name,
            PreampDb: 0.0,
            Bands: [.. DefaultBandFrequenciesHz.Select(freq => new EqBand(freq, 0.0))]);
}
