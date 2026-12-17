using System.Text.Json;
using System.Text.Json.Serialization;
using Ungenuity.Audio.Windows.IO;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Windows.Profiles;

public sealed class JsonProfileStore : IProfileStore
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly string? _legacyFilePath;

    public JsonProfileStore(string? filePathOverride = null, string? legacyFilePathOverride = null)
    {
        bool usingDefaultPath = string.IsNullOrWhiteSpace(filePathOverride);
        FilePath = usingDefaultPath
            ? GetDefaultFilePath()
            : Path.GetFullPath(filePathOverride!.Trim());

        _legacyFilePath = !string.IsNullOrWhiteSpace(legacyFilePathOverride)
            ? Path.GetFullPath(legacyFilePathOverride.Trim())
            : usingDefaultPath
                ? GetLegacyFilePath()
                : null;
    }

    public string FilePath { get; }

    public static string GetDefaultFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "Ungenuity", "profiles.json");
    }

    public static string GetLegacyFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "CloudControl", "profiles.json");
    }

    public async Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            return document.Profiles.AsReadOnly();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            return document.Profiles.FirstOrDefault(
                p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Name);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            int existingIndex = document.Profiles.FindIndex(
                p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));

            if (existingIndex >= 0)
            {
                document.Profiles[existingIndex] = profile;
            }
            else
            {
                document.Profiles.Add(profile);
            }

            if (string.IsNullOrWhiteSpace(document.ActiveProfileId))
            {
                document = document with { ActiveProfileId = profile.Id };
            }

            await PersistLockedAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task DeleteAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            int removed = document.Profiles.RemoveAll(
                p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));

            if (removed == 0)
            {
                return;
            }

            string? nextActiveId = string.Equals(document.ActiveProfileId, profileId, StringComparison.OrdinalIgnoreCase)
                ? document.Profiles.FirstOrDefault()?.Id
                : document.ActiveProfileId;

            document = document with { ActiveProfileId = nextActiveId };
            await PersistLockedAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            return document.ActiveProfileId;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);

            if (profileId is not null)
            {
                UserProfile? matched = document.Profiles.FirstOrDefault(
                    p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));

                if (matched is null)
                {
                    throw new KeyNotFoundException($"Profile '{profileId}' was not found in '{FilePath}'.");
                }

                profileId = matched.Id;
            }

            document = document with { ActiveProfileId = profileId };
            await PersistLockedAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public static IReadOnlyList<UserProfile> CreateDefaultProfiles() =>
        UserProfile.CreateDefaultProfiles();

    private async Task<ProfileStoreDocument> LoadOrInitializeLockedAsync(CancellationToken cancellationToken)
    {
        await TryMigrateLegacyProfilesLockedAsync(cancellationToken).ConfigureAwait(false);

        if (!File.Exists(FilePath))
        {
            var seeded = CreateSeedDocument();
            await PersistLockedAsync(seeded, cancellationToken).ConfigureAwait(false);
            return seeded;
        }

        string json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            var seeded = CreateSeedDocument();
            await PersistLockedAsync(seeded, cancellationToken).ConfigureAwait(false);
            return seeded;
        }

        var loaded = JsonSerializer.Deserialize<ProfileStoreDocument>(json, SerializerOptions);
        if (loaded is null || loaded.Profiles is null)
        {
            var seeded = CreateSeedDocument();
            await PersistLockedAsync(seeded, cancellationToken).ConfigureAwait(false);
            return seeded;
        }

        return loaded;
    }

    private async Task TryMigrateLegacyProfilesLockedAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(FilePath) ||
            string.IsNullOrWhiteSpace(_legacyFilePath) ||
            string.Equals(FilePath, _legacyFilePath, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(_legacyFilePath))
        {
            return;
        }

        try
        {
            string legacyJson = await File.ReadAllTextAsync(_legacyFilePath, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(legacyJson))
            {
                return;
            }

            ProfileStoreDocument? parsed = JsonSerializer.Deserialize<ProfileStoreDocument>(legacyJson, SerializerOptions);
            if (parsed is null || parsed.Profiles is null)
            {
                return;
            }

            await AtomicFileWriter.WriteAllTextAsync(FilePath, legacyJson, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignore unreadable or corrupt legacy profiles; caller will safely seed defaults.
        }
    }

    private static ProfileStoreDocument CreateSeedDocument()
    {
        var defaults = CreateDefaultProfiles().ToList();
        return new ProfileStoreDocument(
            CurrentSchemaVersion,
            defaults[0].Id,
            defaults);
    }

    private Task PersistLockedAsync(ProfileStoreDocument document, CancellationToken cancellationToken)
    {
        string json = JsonSerializer.Serialize(document, SerializerOptions);
        return AtomicFileWriter.WriteAllTextAsync(FilePath, json, cancellationToken);
    }

    private sealed record ProfileStoreDocument(
        int SchemaVersion,
        string? ActiveProfileId,
        List<UserProfile> Profiles);
}
