using System.Globalization;
using System.Text;
using Ungenuity.Core.Interfaces;

namespace Ungenuity.Hardware.Hid.Diagnostics;

/// <summary>
/// Thread-safe, opt-in hexadecimal HID packet trace logger writing to <c>%AppData%\Ungenuity\hid-trace.log</c>.
/// Disabled by default (performs zero disk I/O while disabled).
/// </summary>
public sealed class FileHidTraceLogger : IHidTraceLogger
{
    private readonly Lock _writeGate = new();
    private bool _isEnabled;

    public static string DefaultLogFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Ungenuity",
        "hid-trace.log");

    public FileHidTraceLogger(string? logFilePath = null, bool enabled = false)
    {
        LogFilePath = string.IsNullOrWhiteSpace(logFilePath)
            ? DefaultLogFilePath
            : Path.GetFullPath(logFilePath.Trim());
        _isEnabled = enabled;
    }

    public string LogFilePath { get; }

    public bool IsEnabled
    {
        get => Volatile.Read(ref _isEnabled);
        set => Volatile.Write(ref _isEnabled, value);
    }

    public void LogTx(string deviceLabel, ReadOnlySpan<byte> report)
    {
        if (!IsEnabled)
        {
            return;
        }

        string hex = FormatHex(report);
        WriteLine(deviceLabel, $"TX -> ({report.Length}B) {hex}");
    }

    public void LogRx(string deviceLabel, ReadOnlySpan<byte> report)
    {
        if (!IsEnabled)
        {
            return;
        }

        string hex = FormatHex(report);
        WriteLine(deviceLabel, $"RX <- ({report.Length}B) {hex}");
    }

    public void LogTimeout(string deviceLabel, string operation, TimeSpan timeout)
    {
        if (!IsEnabled)
        {
            return;
        }

        string op = string.IsNullOrWhiteSpace(operation) ? "Query" : operation.Trim();
        int ms = (int)Math.Round(timeout.TotalMilliseconds, MidpointRounding.AwayFromZero);
        WriteLine(deviceLabel, string.Create(CultureInfo.InvariantCulture, $"TIMEOUT ({ms} ms) {op}"));
    }

    public void LogInfo(string deviceLabel, string message)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        WriteLine(deviceLabel, $"INFO {message.Trim()}");
    }

    private void WriteLine(string deviceLabel, string payload)
    {
        string label = string.IsNullOrWhiteSpace(deviceLabel) ? "HID" : deviceLabel.Trim();
        string line = string.Create(
            CultureInfo.InvariantCulture,
            $"[{DateTimeOffset.UtcNow:O}] [{label}] {payload}{Environment.NewLine}");

        try
        {
            lock (_writeGate)
            {
                string? dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.AppendAllText(LogFilePath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Never let diagnostic trace logging interrupt or crash HID communication.
        }
    }

    private static string FormatHex(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return string.Empty;
        }

        return Convert.ToHexString(data);
    }
}
