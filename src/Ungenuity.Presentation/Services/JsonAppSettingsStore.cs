using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Presentation.Services;

/// <summary>
/// Persists application-level preferences to JSON using atomic temp-file writes with a safe in-memory fallback.
/// </summary>
public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly Lock _ioLock = new();
    private AppSettings? _cached;

    public JsonAppSettingsStore(string? filePathOverride = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePathOverride)
            ? GetDefaultFilePath()
            : Path.GetFullPath(filePathOverride.Trim());
    }

    public string FilePath { get; }

    public static string GetDefaultFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Path.GetTempPath();
        }

        return Path.Combine(appData, "Ungenuity", "settings.json");
    }

    public AppSettings Load()
    {
        lock (_ioLock)
        {
            if (_cached is not null)
            {
                return _cached;
            }

            try
            {
                if (!File.Exists(FilePath))
                {
                    _cached = AppSettings.Default;
                    return _cached;
                }

                string json = File.ReadAllText(FilePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    _cached = AppSettings.Default;
                    return _cached;
                }

                _cached = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? AppSettings.Default;
                return _cached;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _cached = AppSettings.Default;
                return _cached;
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_ioLock)
        {
            _cached = settings;
            string json = JsonSerializer.Serialize(settings, SerializerOptions);

            try
            {
                WriteAtomically(FilePath, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep updated in-memory settings when disk is read-only or unavailable.
            }
        }
    }

    private static void WriteAtomically(string targetPath, string content)
    {
        string fullTargetPath = Path.GetFullPath(targetPath);
        string? directory = Path.GetDirectoryName(fullTargetPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new IOException($"Target path '{targetPath}' must include a directory.");
        }

        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $"{Path.GetFileName(fullTargetPath)}.{Guid.NewGuid():N}.tmp");
        byte[] payload = Utf8WithoutBom.GetBytes(content);

        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096))
            {
                stream.Write(payload, 0, payload.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullTargetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of failed temp write.
            }

            throw;
        }
    }
}
