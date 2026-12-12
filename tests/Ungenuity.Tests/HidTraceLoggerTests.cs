using Ungenuity.Hardware.Hid.Diagnostics;

namespace Ungenuity.Tests;

public sealed class HidTraceLoggerTests
{
    [Fact]
    public void FileHidTraceLogger_WhenDisabled_PerformsZeroDiskIoAndLogsWhenEnabled()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ungenuity-trace-test-{Guid.NewGuid():N}");
        string logPath = Path.Combine(tempDir, "hid-trace.log");

        try
        {
            var logger = new FileHidTraceLogger(logPath, enabled: false);
            Assert.False(logger.IsEnabled);
            Assert.Equal(Path.GetFullPath(logPath), logger.LogFilePath);

            logger.LogTx("Cloud3W", [0x66, 0x82, 0x00]);
            logger.LogRx("Cloud3W", [0x66, 0x82, 0x01]);
            logger.LogTimeout("Cloud3W", "GetBattery", TimeSpan.FromMilliseconds(900));
            logger.LogInfo("Cloud3W", "Ignored");

            Assert.False(Directory.Exists(tempDir));
            Assert.False(File.Exists(logPath));

            logger.IsEnabled = true;
            logger.LogTx("Cloud3W", [0x66, 0x82, 0x00]);
            logger.LogRx("Cloud3W", [0x66, 0x82, 0x01]);
            logger.LogTimeout("Cloud3W", "GetBattery", TimeSpan.FromMilliseconds(900));

            Assert.True(File.Exists(logPath));
            string[] lines = File.ReadAllLines(logPath);
            Assert.Equal(3, lines.Length);
            Assert.Contains("[Cloud3W] TX -> (3B) 668200", lines[0], StringComparison.Ordinal);
            Assert.Contains("[Cloud3W] RX <- (3B) 668201", lines[1], StringComparison.Ordinal);
            Assert.Contains("[Cloud3W] TIMEOUT (900 ms) GetBattery", lines[2], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
