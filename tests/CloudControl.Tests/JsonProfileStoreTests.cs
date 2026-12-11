using CloudControl.Audio.Windows.Profiles;
using CloudControl.Core.Models;

namespace CloudControl.Tests;

public sealed class JsonProfileStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "CloudControlTests",
        $"ProfileStore_{Guid.NewGuid():N}");

    private readonly string _storePath;

    public JsonProfileStoreTests()
    {
        Directory.CreateDirectory(_tempDir);
        _storePath = Path.Combine(_tempDir, "profiles.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAllAsync_SeedsFourDefaultPresetsOnFirstRun()
    {
        var store = new JsonProfileStore(_storePath);

        IReadOnlyList<UserProfile> profiles = await store.LoadAllAsync();
        string? activeId = await store.GetActiveProfileIdAsync();

        Assert.True(File.Exists(_storePath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        Assert.Equal("flat", activeId);

        Assert.Equal(
            ["Flat", "Competitive FPS", "Music", "Voice / Calls"],
            profiles.Select(p => p.Name).ToArray());
        Assert.All(profiles, p => Assert.Equal(EqProfile.ExpectedBandCount, p.EqProfile.Bands.Count));
    }

    [Fact]
    public async Task SaveLoadDeleteAndActiveProfile_RoundTripsAcrossStoreInstances()
    {
        var writerStore = new JsonProfileStore(_storePath);
        _ = await writerStore.LoadAllAsync();

        var customProfile = new UserProfile(
            Id: "cinema-hesuvi",
            Name: "Cinema HeSuVi",
            EqProfile: new EqProfile(
                "Cinema HeSuVi",
                -1.0,
                EqProfile.DefaultBandFrequenciesHz.Select((f, idx) => new EqBand(f, idx - 4.0)).ToArray()),
            MicDspSettings: new MicDspSettings(
                RnNoiseEnabled: true,
                RnnoiseChunkData: "CHUNKDATA_HEX",
                HighPassEnabled: true,
                HighPassHz: 95.0,
                LowGainDb: -1.0,
                MidGainDb: 1.5,
                HighGainDb: 2.0,
                GainDb: 1.5),
            SpatialMode: SpatialMode.HeSuVi,
            HeSuViWavPath: @"C:\Program Files\EqualizerAPO\config\HeSuVi\atmos.wav",
            SidetoneEnabled: true,
            SidetoneLevelPercent: 72);

        await writerStore.SaveAsync(customProfile);
        await writerStore.SetActiveProfileIdAsync("cinema-hesuvi");

        // Verify fresh reader instance loads exact persisted values from disk.
        var readerStore = new JsonProfileStore(_storePath);
        UserProfile? loaded = await readerStore.LoadAsync("cinema-hesuvi");
        string? activeId = await readerStore.GetActiveProfileIdAsync();

        Assert.NotNull(loaded);
        Assert.Equal("cinema-hesuvi", activeId);
        Assert.Equal(customProfile.Name, loaded.Name);
        Assert.Equal(customProfile.SpatialMode, loaded.SpatialMode);
        Assert.Equal(customProfile.HeSuViWavPath, loaded.HeSuViWavPath);
        Assert.Equal(customProfile.SidetoneEnabled, loaded.SidetoneEnabled);
        Assert.Equal(customProfile.SidetoneLevelPercent, loaded.SidetoneLevelPercent);
        Assert.Equal(customProfile.MicDspSettings, loaded.MicDspSettings);
        Assert.Equal(customProfile.EqProfile.PreampDb, loaded.EqProfile.PreampDb);
        Assert.Equal(customProfile.EqProfile.Bands, loaded.EqProfile.Bands);

        // Deleting active profile falls back cleanly to the first remaining profile.
        await readerStore.DeleteAsync("cinema-hesuvi");
        Assert.Null(await readerStore.LoadAsync("cinema-hesuvi"));
        Assert.Equal("flat", await readerStore.GetActiveProfileIdAsync());
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task SetActiveProfileIdAsync_ThrowsWhenProfileDoesNotExist()
    {
        var store = new JsonProfileStore(_storePath);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.SetActiveProfileIdAsync("does-not-exist"));
    }
}
