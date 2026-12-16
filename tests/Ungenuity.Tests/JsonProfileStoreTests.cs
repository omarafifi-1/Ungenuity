using Ungenuity.Audio.Windows.Profiles;
using Ungenuity.Core.Models;

namespace Ungenuity.Tests;

public sealed class JsonProfileStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "UngenuityTests",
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
            SidetoneLevelPercent: 72,
            EqBypassed: true);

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
        Assert.True(loaded.EqBypassed);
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

    [Fact]
    public void GetDefaultFilePath_PointsToAppDataUngenuityProfilesJson()
    {
        string expectedSuffix = Path.Combine("Ungenuity", "profiles.json");
        Assert.EndsWith(expectedSuffix, JsonProfileStore.GetDefaultFilePath(), StringComparison.OrdinalIgnoreCase);

        string legacySuffix = Path.Combine("CloudControl", "profiles.json");
        Assert.EndsWith(legacySuffix, JsonProfileStore.GetLegacyFilePath(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LoadAllAsync_MigratesLegacyCloudControlProfilesOnceWhenNewFileMissing()
    {
        string legacyPath = Path.Combine(_tempDir, "LegacyCloudControl", "profiles.json");
        var legacyStore = new JsonProfileStore(legacyPath);
        _ = await legacyStore.LoadAllAsync();

        var customProfile = new UserProfile(
            Id: "migrated-custom",
            Name: "Migrated Custom",
            EqProfile: EqProfile.CreateFlat("Migrated Custom"),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.WindowsSonic,
            SidetoneEnabled: true,
            SidetoneLevelPercent: 77);
        await legacyStore.SaveAsync(customProfile);
        await legacyStore.SetActiveProfileIdAsync("migrated-custom");

        string newPath = Path.Combine(_tempDir, "NewUngenuity", "profiles.json");
        var migratedStore = new JsonProfileStore(newPath, legacyPath);

        IReadOnlyList<UserProfile> loadedProfiles = await migratedStore.LoadAllAsync();
        string? activeId = await migratedStore.GetActiveProfileIdAsync();

        Assert.True(File.Exists(newPath));
        Assert.True(File.Exists(legacyPath));
        Assert.Equal("migrated-custom", activeId);
        Assert.Contains(loadedProfiles, p => p.Id == "migrated-custom" && p.SidetoneLevelPercent == 77);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(newPath)!, "*.tmp"));
    }

    [Fact]
    public async Task LoadAllAsync_DoesNotOverwriteExistingUngenuityProfilesWithLegacyFile()
    {
        string legacyPath = Path.Combine(_tempDir, "LegacyCloudControl", "profiles.json");
        var legacyStore = new JsonProfileStore(legacyPath);
        await legacyStore.SaveAsync(new UserProfile(
            Id: "legacy-only",
            Name: "Legacy Only",
            EqProfile: EqProfile.CreateFlat("Legacy Only"),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.Off));

        string newPath = Path.Combine(_tempDir, "NewUngenuity", "profiles.json");
        var newStore = new JsonProfileStore(newPath);
        await newStore.SaveAsync(new UserProfile(
            Id: "new-only",
            Name: "New Only",
            EqProfile: EqProfile.CreateFlat("New Only"),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.Off));

        var reopenedStore = new JsonProfileStore(newPath, legacyPath);
        IReadOnlyList<UserProfile> profiles = await reopenedStore.LoadAllAsync();

        Assert.Contains(profiles, p => p.Id == "new-only");
        Assert.DoesNotContain(profiles, p => p.Id == "legacy-only");
    }

    [Fact]
    public async Task LoadAllAsync_WhenLegacyFileIsCorrupt_FallsBackToSeedingDefaults()
    {
        string legacyPath = Path.Combine(_tempDir, "LegacyCloudControl", "profiles.json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        await File.WriteAllTextAsync(legacyPath, "{ not valid json");

        string newPath = Path.Combine(_tempDir, "NewUngenuity", "profiles.json");
        var store = new JsonProfileStore(newPath, legacyPath);

        IReadOnlyList<UserProfile> profiles = await store.LoadAllAsync();

        Assert.Equal(4, profiles.Count);
        Assert.Equal("flat", await store.GetActiveProfileIdAsync());
        Assert.True(File.Exists(newPath));
    }

    [Fact]
    public async Task LoadAllAsync_DeserializesV100ProfilesJsonWithoutMigrationErrors()
    {
        const string v100Json = """
            {
              "schemaVersion": 1,
              "activeProfileId": "fps-v1",
              "profiles": [
                {
                  "id": "fps-v1",
                  "name": "FPS v1.0",
                  "eqProfile": {
                    "name": "FPS v1.0",
                    "preampDb": -1.5,
                    "bands": [
                      { "frequencyHz": 32, "gainDb": -2.0, "qFactor": 1.41 },
                      { "frequencyHz": 64, "gainDb": -1.0, "qFactor": 1.41 },
                      { "frequencyHz": 125, "gainDb": 0.0, "qFactor": 1.41 },
                      { "frequencyHz": 250, "gainDb": 0.0, "qFactor": 1.41 },
                      { "frequencyHz": 500, "gainDb": 0.5, "qFactor": 1.41 },
                      { "frequencyHz": 1000, "gainDb": 1.0, "qFactor": 1.41 },
                      { "frequencyHz": 2000, "gainDb": 2.0, "qFactor": 1.41 },
                      { "frequencyHz": 4000, "gainDb": 3.0, "qFactor": 1.41 },
                      { "frequencyHz": 8000, "gainDb": 2.5, "qFactor": 1.41 },
                      { "frequencyHz": 16000, "gainDb": 1.0, "qFactor": 1.41 }
                    ]
                  },
                  "micDspSettings": {
                    "rnNoiseEnabled": true,
                    "rnnoiseChunkData": null,
                    "highPassEnabled": true,
                    "highPassHz": 90,
                    "lowGainDb": -1.0,
                    "midGainDb": 1.5,
                    "highGainDb": 1.0,
                    "gainDb": 0.5
                  },
                  "spatialMode": "dtsHeadphoneX",
                  "heSuViWavPath": null,
                  "sidetoneEnabled": true,
                  "sidetoneLevelPercent": 65
                }
              ]
            }
            """;

        await File.WriteAllTextAsync(_storePath, v100Json);

        var store = new JsonProfileStore(_storePath);
        IReadOnlyList<UserProfile> profiles = await store.LoadAllAsync();
        string? activeId = await store.GetActiveProfileIdAsync();

        Assert.Equal("fps-v1", activeId);
        var loaded = Assert.Single(profiles);
        Assert.Equal("FPS v1.0", loaded.Name);
        Assert.Equal(SpatialMode.DtsHeadphoneX, loaded.SpatialMode);
        Assert.True(loaded.SidetoneEnabled);
        Assert.Equal(65, loaded.SidetoneLevelPercent);
        Assert.Null(loaded.AutoPowerOffMinutes);
        Assert.Null(loaded.VoicePromptsEnabled);
        Assert.Null(loaded.HardwareEqEnabled);
        Assert.False(loaded.EqBypassed);
    }
}
