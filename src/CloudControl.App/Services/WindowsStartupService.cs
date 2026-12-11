using System.IO;
using System.Reflection;
using System.Security;
using Microsoft.Win32;

namespace CloudControl.App.Services;

public sealed class WindowsStartupService : IWindowsStartupService
{
    public const string RunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "CloudControl";

    private readonly string _executablePath;

    public WindowsStartupService(string? executablePathOverride = null)
    {
        string? resolved = !string.IsNullOrWhiteSpace(executablePathOverride)
            ? executablePathOverride.Trim()
            : Environment.ProcessPath;

        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = Assembly.GetEntryAssembly()?.Location;
        }

        _executablePath = resolved ?? string.Empty;
    }

    public bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistrySubKey, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunRegistrySubKey, writable: true)
            ?? throw new InvalidOperationException($"Unable to open HKCU\\{RunRegistrySubKey}.");

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(_executablePath))
            {
                throw new InvalidOperationException("Cannot register Windows startup because the application executable path could not be resolved.");
            }

            key.SetValue(ValueName, $"\"{_executablePath}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
