using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Ungenuity.Presentation.Services;
#if WINDOWS
using System.Reflection;
using System.Security;
using Microsoft.Win32;
#endif

namespace Ungenuity.App.Avalonia.Services;

public sealed class AvaloniaPlatformShellService : IPlatformShellService
{
    private readonly Func<TopLevel?> _topLevelProvider;
    private readonly Action? _onShowMainWindow;
    private readonly Action? _onExitApplication;
#if WINDOWS
    internal const string DefaultRunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "Ungenuity";
    internal const string LegacyValueName = "CloudControl";

    private readonly bool _enableWindowsStartup;
    private readonly string _executablePath;
    private readonly string _runRegistrySubKey;
#endif

    public AvaloniaPlatformShellService(
        Func<TopLevel?> topLevelProvider,
        Action? onShowMainWindow = null,
        Action? onExitApplication = null,
        bool enableWindowsStartup = true,
        string? executablePathOverride = null,
        string? runRegistrySubKeyOverride = null)
    {
        _topLevelProvider = topLevelProvider ?? throw new ArgumentNullException(nameof(topLevelProvider));
        _onShowMainWindow = onShowMainWindow;
        _onExitApplication = onExitApplication;
#if WINDOWS
        _enableWindowsStartup = enableWindowsStartup;
        _runRegistrySubKey = string.IsNullOrWhiteSpace(runRegistrySubKeyOverride)
            ? DefaultRunRegistrySubKey
            : runRegistrySubKeyOverride.Trim();
        _executablePath = ResolveExecutablePath(executablePathOverride);
#else
        _ = enableWindowsStartup;
        _ = executablePathOverride;
        _ = runRegistrySubKeyOverride;
#endif
    }

#if WINDOWS
    internal string ExecutablePath => _executablePath;
#endif

    public bool SupportsLaunchOnStartup
    {
        get
        {
#if WINDOWS
            return _enableWindowsStartup && OperatingSystem.IsWindows();
#else
            return false;
#endif
        }
    }

    public bool IsLaunchOnStartupEnabled()
    {
#if WINDOWS
        if (!SupportsLaunchOnStartup)
        {
            return false;
        }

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
#else
        return false;
#endif
    }

    public void SetLaunchOnStartupEnabled(bool enabled)
    {
#if WINDOWS
        if (!SupportsLaunchOnStartup)
        {
            return;
        }

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(_runRegistrySubKey, writable: true)
            ?? throw new InvalidOperationException($"Unable to open HKCU\\{_runRegistrySubKey}.");

        key.DeleteValue(LegacyValueName, throwOnMissingValue: false);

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
#endif
    }

    public Task CopyTextToClipboardAsync(string text, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested ||
            string.IsNullOrEmpty(text) ||
            global::Avalonia.Application.Current is null)
        {
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            IClipboard? clipboard = _topLevelProvider()?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(text);
            }
        });
    }

    public void RequestShowMainWindow() => _onShowMainWindow?.Invoke();

    public void RequestExitApplication() => _onExitApplication?.Invoke();

    public bool TryLaunchExternalFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = filePath,
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

#if WINDOWS
    private static string ResolveExecutablePath(string? executablePathOverride)
    {
        string? resolved = !string.IsNullOrWhiteSpace(executablePathOverride)
            ? executablePathOverride.Trim().Trim('"')
            : Environment.ProcessPath;

        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = Assembly.GetEntryAssembly()?.Location;
            if (!string.IsNullOrWhiteSpace(resolved) &&
                resolved.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                string exeCandidate = Path.ChangeExtension(resolved, ".exe");
                if (File.Exists(exeCandidate))
                {
                    resolved = exeCandidate;
                }
            }
        }

        return resolved?.Trim().Trim('"') ?? string.Empty;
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
#endif
}
