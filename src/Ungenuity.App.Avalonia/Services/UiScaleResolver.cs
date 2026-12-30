using System.Globalization;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Avalonia.Services;

public sealed record UiScaleResolution(double? GlobalScaleFactor, string Source);

/// <summary>
/// Resolves and applies native Avalonia global UI scaling via <c>AVALONIA_GLOBAL_SCALE_FACTOR</c>
/// before <c>BuildAvaloniaApp()</c> runs, without spawning subprocesses.
/// </summary>
public static class UiScaleResolver
{
    public const string GlobalScaleFactorEnvVar = "AVALONIA_GLOBAL_SCALE_FACTOR";
    public const string ScreenScaleFactorsEnvVar = "AVALONIA_SCREEN_SCALE_FACTORS";

    public const double MinScaleFactor = 1.0;
    public const double MaxScaleFactor = 2.0;
    private const double BaseDpi = 96.0;

    public static UiScaleResolution ApplyFromSettings(IAppSettingsStore? settingsStore = null) =>
        ApplyFromSettings(
            settingsStore ?? new JsonAppSettingsStore(),
            OperatingSystem.IsLinux(),
            Environment.GetEnvironmentVariable,
            Environment.SetEnvironmentVariable,
            ReadTextFileSafe,
            homeDirectory: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            xdgConfigHome: Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));

    internal static UiScaleResolution ApplyFromSettings(
        IAppSettingsStore? settingsStore,
        bool isLinux,
        Func<string, string?> getEnvironmentVariable,
        Action<string, string?> setEnvironmentVariable,
        Func<string, string?> readTextFile,
        string? homeDirectory,
        string? xdgConfigHome)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(setEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(readTextFile);

        string uiScale = UiScaleSetting.Auto;
        if (settingsStore is not null)
        {
            try
            {
                uiScale = settingsStore.Load().UiScale;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                uiScale = UiScaleSetting.Auto;
            }
        }

        UiScaleResolution resolution = Resolve(
            uiScale,
            isLinux,
            getEnvironmentVariable,
            readTextFile,
            homeDirectory,
            xdgConfigHome);

        if (resolution.GlobalScaleFactor is double factor)
        {
            setEnvironmentVariable(GlobalScaleFactorEnvVar, FormatScaleFactor(factor));
        }

        return resolution;
    }

    public static UiScaleResolution Resolve(
        string? uiScaleSetting,
        bool isLinux,
        Func<string, string?>? getEnvironmentVariable = null,
        Func<string, string?>? readTextFile = null,
        string? homeDirectory = null,
        string? xdgConfigHome = null)
    {
        Func<string, string?> getEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        Func<string, string?> readFile = readTextFile ?? ReadTextFileSafe;

        // 1. Leave Windows (and other non-Linux platforms) native DPI untouched regardless of UiScale.
        if (!isLinux)
        {
            return new UiScaleResolution(null, "PlatformNative");
        }

        // 2. Respect externally provided Avalonia scale env vars without overwriting them.
        if (!string.IsNullOrWhiteSpace(getEnv(GlobalScaleFactorEnvVar)) ||
            !string.IsNullOrWhiteSpace(getEnv(ScreenScaleFactorsEnvVar)))
        {
            return new UiScaleResolution(null, "ExternalEnvironment");
        }

        // 3. Apply explicit user-selected UI scale directly on Linux.
        if (UiScaleSetting.TryGetExplicitScaleFactor(uiScaleSetting) is double explicitFactor)
        {
            return new UiScaleResolution(ClampScale(explicitFactor), "ExplicitSetting");
        }

        // 4. Linux Auto detection via lightweight env vars and config files (zero subprocesses).
        if (TryParsePositiveFiniteDouble(getEnv("QT_SCALE_FACTOR"), out double qtScale))
        {
            return new UiScaleResolution(ClampScale(qtScale), "QT_SCALE_FACTOR");
        }

        if (TryParseScreenScaleFactors(getEnv("QT_SCREEN_SCALE_FACTORS"), out double qtScreenScale))
        {
            return new UiScaleResolution(ClampScale(qtScreenScale), "QT_SCREEN_SCALE_FACTORS");
        }

        bool hasGdkScale = TryParsePositiveFiniteDouble(getEnv("GDK_SCALE"), out double gdkScale);
        bool hasGdkDpiScale = TryParsePositiveFiniteDouble(getEnv("GDK_DPI_SCALE"), out double gdkDpiScale);
        if (hasGdkScale && hasGdkDpiScale)
        {
            double combined = gdkScale * gdkDpiScale;
            if (combined > 1.0)
            {
                return new UiScaleResolution(ClampScale(combined), "GDK_SCALE*GDK_DPI_SCALE");
            }
        }
        else if (hasGdkScale && gdkScale > 1.0)
        {
            return new UiScaleResolution(ClampScale(gdkScale), "GDK_SCALE");
        }
        else if (hasGdkDpiScale && gdkDpiScale > 1.0)
        {
            return new UiScaleResolution(ClampScale(gdkDpiScale), "GDK_DPI_SCALE");
        }

        string? configDir = !string.IsNullOrWhiteSpace(xdgConfigHome)
            ? xdgConfigHome.Trim()
            : !string.IsNullOrWhiteSpace(homeDirectory)
                ? Path.Combine(homeDirectory.Trim(), ".config")
                : null;

        if (!string.IsNullOrWhiteSpace(configDir))
        {
            string? kdeGlobals = readFile(Path.Combine(configDir, "kdeglobals"));
            if (!string.IsNullOrWhiteSpace(kdeGlobals))
            {
                if (TryResolveKdeGlobalsScale(kdeGlobals, out double kdeScale, out string kdeSource))
                {
                    return new UiScaleResolution(ClampScale(kdeScale), kdeSource);
                }
            }

            string? kcmFonts = readFile(Path.Combine(configDir, "kcmfonts"));
            if (!string.IsNullOrWhiteSpace(kcmFonts) &&
                TryReadIniValue(kcmFonts, "General", "forceFontDPI", out string? kcmDpiRaw) &&
                TryParsePositiveFiniteDouble(kcmDpiRaw, out double kcmDpi) &&
                kcmDpi / BaseDpi > 1.0)
            {
                return new UiScaleResolution(ClampScale(kcmDpi / BaseDpi), "kcmfonts:forceFontDPI");
            }

            string? xsettingsd = readFile(Path.Combine(configDir, "xsettingsd", "xsettingsd.conf"));
            if (!string.IsNullOrWhiteSpace(xsettingsd) &&
                TryResolveXSettingsdScale(xsettingsd, out double xsettingsScale, out string xsettingsSource))
            {
                return new UiScaleResolution(ClampScale(xsettingsScale), xsettingsSource);
            }
        }

        if (!string.IsNullOrWhiteSpace(homeDirectory))
        {
            string trimmedHome = homeDirectory.Trim();
            foreach (string fileName in new[] { ".Xresources", ".Xdefaults" })
            {
                string? xresources = readFile(Path.Combine(trimmedHome, fileName));
                if (!string.IsNullOrWhiteSpace(xresources) &&
                    TryResolveXResourcesDpiScale(xresources, out double xftScale))
                {
                    return new UiScaleResolution(ClampScale(xftScale), "Xresources:Xft.dpi");
                }
            }
        }

        return new UiScaleResolution(null, "Default");
    }

    public static string FormatScaleFactor(double factor) =>
        ClampScale(factor).ToString("0.##", CultureInfo.InvariantCulture);

    private static double ClampScale(double value)
    {
        double clamped = Math.Clamp(value, MinScaleFactor, MaxScaleFactor);
        return Math.Round(clamped, 2, MidpointRounding.AwayFromZero);
    }

    private static bool TryResolveKdeGlobalsScale(string content, out double scale, out string source)
    {
        if (TryReadIniValue(content, "KScreen", "ScaleFactor", out string? scaleRaw) &&
            TryParsePositiveFiniteDouble(scaleRaw, out double scaleFactor) &&
            scaleFactor > 1.0)
        {
            scale = scaleFactor;
            source = "kdeglobals:ScaleFactor";
            return true;
        }

        if (TryReadIniValue(content, "KScreen", "ScreenScaleFactors", out string? screenFactorsRaw) &&
            TryParseScreenScaleFactors(screenFactorsRaw, out double screenFactor))
        {
            scale = screenFactor;
            source = "kdeglobals:ScreenScaleFactors";
            return true;
        }

        if (TryReadIniValue(content, "General", "forceFontDPI", out string? dpiRaw) &&
            TryParsePositiveFiniteDouble(dpiRaw, out double dpi) &&
            dpi / BaseDpi > 1.0)
        {
            scale = dpi / BaseDpi;
            source = "kdeglobals:forceFontDPI";
            return true;
        }

        scale = 1.0;
        source = string.Empty;
        return false;
    }

    private static bool TryResolveXSettingsdScale(string content, out double scale, out string source)
    {
        double? xftScale = null;
        double? gdkWindowScale = null;

        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            if (string.Equals(parts[0], "Xft/DPI", StringComparison.OrdinalIgnoreCase) &&
                TryParsePositiveFiniteDouble(parts[1], out double xftDpiRaw))
            {
                double candidate = (xftDpiRaw / 1024.0) / BaseDpi;
                if (candidate > 1.0)
                {
                    xftScale = candidate;
                }
            }
            else if (string.Equals(parts[0], "Gdk/WindowScalingFactor", StringComparison.OrdinalIgnoreCase) &&
                     TryParsePositiveFiniteDouble(parts[1], out double gdkFactor) &&
                     gdkFactor > 1.0)
            {
                gdkWindowScale = gdkFactor;
            }
        }

        if (xftScale.HasValue)
        {
            scale = xftScale.Value;
            source = "xsettingsd:Xft/DPI";
            return true;
        }

        if (gdkWindowScale.HasValue)
        {
            scale = gdkWindowScale.Value;
            source = "xsettingsd:Gdk/WindowScalingFactor";
            return true;
        }

        scale = 1.0;
        source = string.Empty;
        return false;
    }

    private static bool TryResolveXResourcesDpiScale(string content, out double scale)
    {
        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('!') || line.StartsWith('#'))
            {
                continue;
            }

            int colonIndex = line.IndexOf(':');
            if (colonIndex <= 0)
            {
                continue;
            }

            string key = line[..colonIndex].Trim();
            if (!string.Equals(key, "Xft.dpi", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string valuePart = line[(colonIndex + 1)..].Trim();
            if (TryParsePositiveFiniteDouble(valuePart, out double dpi) && dpi / BaseDpi > 1.0)
            {
                scale = dpi / BaseDpi;
                return true;
            }
        }

        scale = 1.0;
        return false;
    }

    private static bool TryReadIniValue(string content, string targetSection, string targetKey, out string? value)
    {
        string currentSection = string.Empty;

        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']') && line.Length > 2)
            {
                currentSection = line[1..^1].Trim();
                continue;
            }

            if (!string.Equals(currentSection, targetSection, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int eqIndex = line.IndexOf('=');
            if (eqIndex <= 0)
            {
                continue;
            }

            string key = line[..eqIndex].Trim();
            if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                value = line[(eqIndex + 1)..].Trim();
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryParseScreenScaleFactors(string? raw, out double scale)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            foreach (string rawEntry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eqIndex = rawEntry.LastIndexOf('=');
                string valuePart = eqIndex >= 0 ? rawEntry[(eqIndex + 1)..].Trim() : rawEntry;
                if (TryParsePositiveFiniteDouble(valuePart, out double candidate) && candidate > 1.0)
                {
                    scale = candidate;
                    return true;
                }
            }
        }

        scale = 1.0;
        return false;
    }

    private static bool TryParsePositiveFiniteDouble(string? raw, out double result)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed) &&
            parsed > 0.0)
        {
            result = parsed;
            return true;
        }

        result = 0.0;
        return false;
    }

    private static string? ReadTextFileSafe(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
