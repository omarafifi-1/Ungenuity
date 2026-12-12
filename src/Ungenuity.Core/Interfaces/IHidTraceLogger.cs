namespace Ungenuity.Core.Interfaces;

/// <summary>
/// Opt-in hexadecimal packet trace logger for troubleshooting HID device communication.
/// </summary>
public interface IHidTraceLogger
{
    bool IsEnabled { get; set; }

    string LogFilePath { get; }

    void LogTx(string deviceLabel, ReadOnlySpan<byte> report);

    void LogRx(string deviceLabel, ReadOnlySpan<byte> report);

    void LogTimeout(string deviceLabel, string operation, TimeSpan timeout);

    void LogInfo(string deviceLabel, string message);
}
