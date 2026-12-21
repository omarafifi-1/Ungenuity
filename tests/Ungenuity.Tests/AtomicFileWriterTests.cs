using System.Text;
using Ungenuity.Audio.Windows.IO;

namespace Ungenuity.Tests;

public sealed class AtomicFileWriterTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "UngenuityTests",
        $"AtomicWriter_{Guid.NewGuid():N}");

    public AtomicFileWriterTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (!Directory.Exists(_tempRoot))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
            }
            catch
            {
                // Best-effort cleanup in test teardown.
            }
        }

        Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void WriteAllText_WhenTargetIsReadOnly_ClearsReadOnlyAndReplacesContent()
    {
        string targetPath = Path.Combine(_tempRoot, "config.txt");
        File.WriteAllText(targetPath, "old-content");
        File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.ReadOnly);

        AtomicFileWriter.WriteAllText(targetPath, "new-content");

        Assert.Equal("new-content", File.ReadAllText(targetPath));
        Assert.Equal((FileAttributes)0, File.GetAttributes(targetPath) & FileAttributes.ReadOnly);
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task WriteAllTextAsync_WhenTargetIsReadOnly_ClearsReadOnlyAndReplacesContent()
    {
        string targetPath = Path.Combine(_tempRoot, "ungenuity_playback.txt");
        await File.WriteAllTextAsync(targetPath, "old-async");
        File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.ReadOnly);

        await AtomicFileWriter.WriteAllTextAsync(targetPath, "new-async");

        Assert.Equal("new-async", await File.ReadAllTextAsync(targetPath));
        Assert.Equal((FileAttributes)0, File.GetAttributes(targetPath) & FileAttributes.ReadOnly);
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task WriteAllTextAsync_WhenMoveHasTransientLock_RetriesWith50MsAnd100MsDelaysAndSucceeds()
    {
        string targetPath = Path.Combine(_tempRoot, "transient.txt");
        var recordedDelays = new List<TimeSpan>();
        int moveAttempts = 0;

        await AtomicFileWriter.WriteAllTextAsync(
            targetPath,
            "updated-after-retry",
            CancellationToken.None,
            moveFile: (src, dst) =>
            {
                moveAttempts++;
                if (moveAttempts == 1)
                {
                    throw new IOException("File temporarily locked by audiodg.exe.");
                }

                if (moveAttempts == 2)
                {
                    throw new UnauthorizedAccessException("Transient denial during reload.");
                }

                File.Move(src, dst, overwrite: true);
            },
            delayAsync: (delay, _) =>
            {
                recordedDelays.Add(delay);
                return Task.CompletedTask;
            });

        Assert.Equal(3, moveAttempts);
        Assert.Equal([TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)], recordedDelays);
        Assert.Equal("updated-after-retry", await File.ReadAllTextAsync(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public void WriteAllText_WhenMoveDeniedAndTargetExists_FallsBackToInPlaceWriteAndCleansUpTempFile()
    {
        string targetPath = Path.Combine(_tempRoot, "locked_sync.txt");
        File.WriteAllText(targetPath, "original");
        File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.ReadOnly);
        var recordedDelays = new List<TimeSpan>();
        int moveAttempts = 0;

        AtomicFileWriter.WriteAllText(
            targetPath,
            "fallback-sync",
            moveFile: (_, _) =>
            {
                moveAttempts++;
                throw new UnauthorizedAccessException("Access to the path is denied.");
            },
            delay: recordedDelays.Add);

        Assert.Equal(3, moveAttempts);
        Assert.Equal([TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)], recordedDelays);
        byte[] bytes = File.ReadAllBytes(targetPath);
        Assert.Equal("fallback-sync", Encoding.UTF8.GetString(bytes));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task WriteAllTextAsync_WhenMoveDeniedAndTargetExists_FallsBackToInPlaceWriteAndCleansUpTempFile()
    {
        string targetPath = Path.Combine(_tempRoot, "locked_async.txt");
        await File.WriteAllTextAsync(targetPath, "original");
        File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.ReadOnly);
        var recordedDelays = new List<TimeSpan>();
        int moveAttempts = 0;

        await AtomicFileWriter.WriteAllTextAsync(
            targetPath,
            "fallback-async",
            CancellationToken.None,
            moveFile: (_, _) =>
            {
                moveAttempts++;
                throw new UnauthorizedAccessException("Access to the path is denied.");
            },
            delayAsync: (delay, _) =>
            {
                recordedDelays.Add(delay);
                return Task.CompletedTask;
            });

        Assert.Equal(3, moveAttempts);
        Assert.Equal([TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)], recordedDelays);
        byte[] bytes = await File.ReadAllBytesAsync(targetPath);
        Assert.Equal("fallback-async", Encoding.UTF8.GetString(bytes));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task WriteAllTextAsync_WhenMoveDeniedAndTargetMissing_PreservesTargetPathAndCleansUpTempFile()
    {
        string targetPath = Path.Combine(_tempRoot, "missing_denied.txt");
        string fullTargetPath = Path.GetFullPath(targetPath);
        int moveAttempts = 0;

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            AtomicFileWriter.WriteAllTextAsync(
                targetPath,
                "content",
                CancellationToken.None,
                moveFile: (_, _) =>
                {
                    moveAttempts++;
                    throw new UnauthorizedAccessException("Access to the path is denied.");
                },
                delayAsync: (_, _) => Task.CompletedTask));

        Assert.Equal(3, moveAttempts);
        Assert.Contains(fullTargetPath, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task WriteAllTextAsync_WhenMoveThrowsIoException_PreservesTargetPathAndCleansUpTempFile()
    {
        string targetPath = Path.Combine(_tempRoot, "io_failure.txt");
        string fullTargetPath = Path.GetFullPath(targetPath);
        await File.WriteAllTextAsync(targetPath, "original");
        int moveAttempts = 0;

        var ex = await Assert.ThrowsAsync<IOException>(() =>
            AtomicFileWriter.WriteAllTextAsync(
                targetPath,
                "content",
                CancellationToken.None,
                moveFile: (_, _) =>
                {
                    moveAttempts++;
                    throw new IOException("The process cannot access the file.");
                },
                delayAsync: (_, _) => Task.CompletedTask));

        Assert.Equal(3, moveAttempts);
        Assert.Contains(fullTargetPath, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("original", await File.ReadAllTextAsync(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }
}
