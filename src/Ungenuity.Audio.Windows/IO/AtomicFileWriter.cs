using System.Runtime.ExceptionServices;
using System.Text;

namespace Ungenuity.Audio.Windows.IO;

internal static class AtomicFileWriter
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan[] MoveRetryDelays =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
    ];

    public static void WriteAllText(string targetPath, string content) =>
        WriteAllText(targetPath, content, moveFile: null, delay: null);

    internal static void WriteAllText(
        string targetPath,
        string content,
        Action<string, string>? moveFile,
        Action<TimeSpan>? delay = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(content);

        Action<string, string> move = moveFile ?? DefaultMoveFile;
        Action<TimeSpan> wait = delay ?? Thread.Sleep;

        var (fullTargetPath, directory, tempPath) = PreparePaths(targetPath);
        byte[] payload = Utf8WithoutBom.GetBytes(content);

        try
        {
            Directory.CreateDirectory(directory);

            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload, 0, payload.Length);
                stream.Flush(flushToDisk: true);
            }

            Exception? lastMoveException = null;
            bool moved = false;

            for (int attempt = 0; attempt <= MoveRetryDelays.Length; attempt++)
            {
                ClearReadOnlyIfSet(fullTargetPath);

                try
                {
                    move(tempPath, fullTargetPath);
                    moved = true;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastMoveException = ex;
                    if (attempt < MoveRetryDelays.Length)
                    {
                        wait(MoveRetryDelays[attempt]);
                    }
                }
            }

            if (!moved)
            {
                if (lastMoveException is UnauthorizedAccessException && File.Exists(fullTargetPath))
                {
                    ClearReadOnlyIfSet(fullTargetPath);
                    using var targetStream = new FileStream(
                        fullTargetPath,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.ReadWrite);
                    targetStream.Write(payload, 0, payload.Length);
                    targetStream.Flush(flushToDisk: true);
                }
                else
                {
                    ExceptionDispatchInfo.Capture(lastMoveException!).Throw();
                }
            }
        }
        catch (UnauthorizedAccessException ex) when (!ContainsExactTargetPath(ex.Message, fullTargetPath, tempPath))
        {
            throw new UnauthorizedAccessException($"Failed to write '{fullTargetPath}': {ex.Message}", ex);
        }
        catch (IOException ex) when (!ContainsExactTargetPath(ex.Message, fullTargetPath, tempPath))
        {
            throw new IOException($"Failed to write '{fullTargetPath}': {ex.Message}", ex);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    public static Task WriteAllTextAsync(
        string targetPath,
        string content,
        CancellationToken cancellationToken = default) =>
        WriteAllTextAsync(targetPath, content, cancellationToken, moveFile: null, delayAsync: null);

    internal static async Task WriteAllTextAsync(
        string targetPath,
        string content,
        CancellationToken cancellationToken,
        Action<string, string>? moveFile,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();

        Action<string, string> move = moveFile ?? DefaultMoveFile;
        Func<TimeSpan, CancellationToken, Task> waitAsync = delayAsync ?? Task.Delay;

        var (fullTargetPath, directory, tempPath) = PreparePaths(targetPath);
        byte[] payload = Utf8WithoutBom.GetBytes(content);

        try
        {
            Directory.CreateDirectory(directory);

            await using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            Exception? lastMoveException = null;
            bool moved = false;

            for (int attempt = 0; attempt <= MoveRetryDelays.Length; attempt++)
            {
                ClearReadOnlyIfSet(fullTargetPath);

                try
                {
                    move(tempPath, fullTargetPath);
                    moved = true;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastMoveException = ex;
                    if (attempt < MoveRetryDelays.Length)
                    {
                        await waitAsync(MoveRetryDelays[attempt], cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (!moved)
            {
                if (lastMoveException is UnauthorizedAccessException && File.Exists(fullTargetPath))
                {
                    ClearReadOnlyIfSet(fullTargetPath);
                    await using var targetStream = new FileStream(
                        fullTargetPath,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.ReadWrite,
                        bufferSize: 4096,
                        useAsync: true);
                    await targetStream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                    await targetStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    targetStream.Flush(flushToDisk: true);
                }
                else
                {
                    ExceptionDispatchInfo.Capture(lastMoveException!).Throw();
                }
            }
        }
        catch (UnauthorizedAccessException ex) when (!ContainsExactTargetPath(ex.Message, fullTargetPath, tempPath))
        {
            throw new UnauthorizedAccessException($"Failed to write '{fullTargetPath}': {ex.Message}", ex);
        }
        catch (IOException ex) when (!ContainsExactTargetPath(ex.Message, fullTargetPath, tempPath))
        {
            throw new IOException($"Failed to write '{fullTargetPath}': {ex.Message}", ex);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static void DefaultMoveFile(string sourcePath, string destinationPath) =>
        File.Move(sourcePath, destinationPath, overwrite: true);

    private static void ClearReadOnlyIfSet(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (FileNotFoundException)
        {
            // Target disappeared concurrently; proceed with move.
        }
    }

    private static bool ContainsExactTargetPath(string message, string fullTargetPath, string tempPath) =>
        message.Contains(fullTargetPath, StringComparison.OrdinalIgnoreCase) &&
        !message.Contains(tempPath, StringComparison.OrdinalIgnoreCase);

    private static (string FullTargetPath, string Directory, string TempPath) PreparePaths(string targetPath)
    {
        string fullTargetPath = Path.GetFullPath(targetPath);
        string? directory = Path.GetDirectoryName(fullTargetPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException($"Target path '{targetPath}' must include a directory.", nameof(targetPath));
        }

        string fileName = Path.GetFileName(fullTargetPath);
        string tempPath = Path.Combine(directory, $"{fileName}.{Guid.NewGuid():N}.tmp");
        return (fullTargetPath, directory, tempPath);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of failed temp write.
        }
    }
}
