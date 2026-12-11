using System.Globalization;
using System.IO;
using System.Text;

namespace CloudControl.App.Services;

public static class StartupLogger
{
    private static readonly Lock WriteGate = new();

    public static string DefaultLogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "CloudControl",
        "startup.log");

    public static string LocalLogPath { get; } = Path.Combine(
        AppContext.BaseDirectory,
        "startup.log");

    public static void Log(string message, string? logPathOverride = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        string entry = string.Create(
            CultureInfo.InvariantCulture,
            $"[{DateTimeOffset.UtcNow:O}] {message.Trim()}{Environment.NewLine}");

        WriteToTargets(entry, logPathOverride);
    }

    public static void LogException(string context, Exception exception, string? logPathOverride = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        string label = string.IsNullOrWhiteSpace(context) ? "Unhandled" : context.Trim();
        var sb = new StringBuilder();
        sb.Append('[').Append(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)).Append("] ")
            .Append(label).Append(": ").AppendLine(exception.Message)
            .AppendLine(exception.ToString())
            .AppendLine(new string('-', 60));

        WriteToTargets(sb.ToString(), logPathOverride);
    }

    private static void WriteToTargets(string content, string? logPathOverride)
    {
        if (!string.IsNullOrWhiteSpace(logPathOverride))
        {
            AppendSafe(Path.GetFullPath(logPathOverride.Trim()), content);
            return;
        }

        AppendSafe(DefaultLogPath, content);
        if (!string.Equals(LocalLogPath, DefaultLogPath, StringComparison.OrdinalIgnoreCase))
        {
            AppendSafe(LocalLogPath, content);
        }
    }

    private static void AppendSafe(string targetPath, string content)
    {
        try
        {
            lock (WriteGate)
            {
                string? directory = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.AppendAllText(targetPath, content, Encoding.UTF8);
            }
        }
        catch
        {
            // Never let diagnostic logging crash startup or shutdown.
        }
    }
}
