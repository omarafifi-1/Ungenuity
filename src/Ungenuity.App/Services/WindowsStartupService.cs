using System.IO;
using System.Reflection;
using System.Security;
using Microsoft.Win32;

namespace Ungenuity.App.Services;

public sealed class WindowsStartupService
{
    public const string RunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Ungenuity";
    public const string LegacyValueName = "CloudControl";

    private readonly string _executablePath;
    private readonly string _runRegistrySubKey;

    public WindowsStartupService(string? executablePathOverride = null)
        : this(executablePathOverride, RunRegistrySubKey)
    {
    }

    internal WindowsStartupService(string? executablePathOverride, string runRegistrySubKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runRegistrySubKey);

        string? resolved = !string.IsNullOrWhiteSpace(executablePathOverride)
            ? executablePathOverride.Trim()
            : Environment.ProcessPath;

        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = Assembly.GetEntryAssembly()?.Location;
        }

        _executablePath = resolved ?? string.Empty;
        _runRegistrySubKey = runRegistrySubKey;
    }

    public bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runRegistrySubKey, writable: false);
            if (key?.GetValue(LegacyValueName) is not null)
            {
                TryRemoveLegacyValue();
            }

            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void SetEnabled(bool enabled) => SetEnabled(enabled, startMinimized: false);

    public void SetEnabled(bool enabled, bool startMinimized)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(_runRegistrySubKey, writable: true)
            ?? throw new InvalidOperationException($"Unable to open HKCU\\{_runRegistrySubKey}.");

        key.DeleteValue(LegacyValueName, throwOnMissingValue: false);

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(_executablePath))
            {
                throw new InvalidOperationException("Cannot register Windows startup because the application executable path could not be resolved.");
            }

            string command = startMinimized
                ? $"\"{_executablePath}\" --minimized"
                : $"\"{_executablePath}\"";
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    private void TryRemoveLegacyValue()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runRegistrySubKey, writable: true);
            key?.DeleteValue(LegacyValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Best-effort cleanup of legacy CloudControl Run entry.
        }
    }
}
