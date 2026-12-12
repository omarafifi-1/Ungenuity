using Ungenuity.Core.Interfaces;

namespace Ungenuity.Hardware.Hid.Transport;

/// <summary>
/// Manages serialized interrupt Output writes, correlated request/response queries,
/// and background Input report dispatching for an opened <see cref="IHidInterruptStream"/>.
/// </summary>
internal sealed class HidInterruptSession : IAsyncDisposable
{
    private sealed class PendingResponse(Func<ReadOnlyMemory<byte>, bool> matcher)
    {
        public Func<ReadOnlyMemory<byte>, bool> Matcher { get; } = matcher;

        public TaskCompletionSource<byte[]> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly IHidInterruptStream _stream;
    private readonly IHidTraceLogger? _traceLogger;
    private readonly string _deviceLabel;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly Lock _pendingGate = new();
    private readonly CancellationTokenSource _readerCts = new();
    private readonly Task _readerTask;

    private PendingResponse? _pendingResponse;
    private int _disposing;

    public HidInterruptSession(
        IHidInterruptStream stream,
        IHidTraceLogger? traceLogger = null,
        string? deviceLabel = null)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _traceLogger = traceLogger;
        _deviceLabel = string.IsNullOrWhiteSpace(deviceLabel) ? "HID" : deviceLabel.Trim();
        if (_stream.MaxInputReportLength < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stream), "MaxInputReportLength must be at least 1.");
        }

        if (_stream.MaxOutputReportLength < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stream), "MaxOutputReportLength must be at least 1.");
        }

        _readerTask = Task.Run(ReadLoop);
    }

    public string DevicePath => _stream.DevicePath;

    public int MaxInputReportLength => _stream.MaxInputReportLength;

    public int MaxOutputReportLength => _stream.MaxOutputReportLength;

    public event EventHandler<ReadOnlyMemory<byte>>? InputReportReceived;

    public event EventHandler<Exception>? StreamFaulted;

    public async Task SendAsync(byte[] outputReport, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);
        byte[] paddedReport = PrepareOutgoingReport(outputReport);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);
            WriteReportLocked(paddedReport);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<byte[]> QueryAsync(
        byte[] requestReport,
        Func<ReadOnlyMemory<byte>, bool> responseMatcher,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        string? operationName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);
        ArgumentNullException.ThrowIfNull(responseMatcher);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Query timeout must be positive.");
        }

        byte[] paddedReport = PrepareOutgoingReport(requestReport);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        PendingResponse? pending = null;
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);

            pending = new PendingResponse(responseMatcher);
            lock (_pendingGate)
            {
                _pendingResponse = pending;
            }

            WriteReportLocked(paddedReport);
            return await pending.Completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _traceLogger?.LogTimeout(_deviceLabel, operationName ?? $"Query 0x{paddedReport[0]:X2}", timeout);
            throw;
        }
        finally
        {
            if (pending is not null)
            {
                lock (_pendingGate)
                {
                    if (ReferenceEquals(_pendingResponse, pending))
                    {
                        _pendingResponse = null;
                    }
                }
            }

            _ioLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposing, 1) != 0)
        {
            return;
        }

        _readerCts.Cancel();
        CancelPendingQuery();

        try
        {
            _stream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Ignore teardown errors on already-closed HID streams.
        }

        try
        {
            await _readerTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
        {
            // Intentional shutdown; reader exited cleanly.
        }

        _readerCts.Dispose();
        _ioLock.Dispose();
    }

    private byte[] PrepareOutgoingReport(byte[] report)
    {
        ArgumentNullException.ThrowIfNull(report);

        int maxOut = _stream.MaxOutputReportLength;
        if (report.Length == 0 || report.Length > maxOut)
        {
            throw new ArgumentException(
                $"HID output report length {report.Length} must be between 1 and {maxOut} bytes.",
                nameof(report));
        }

        if (report.Length == maxOut)
        {
            return report;
        }

        var padded = new byte[maxOut];
        Buffer.BlockCopy(report, 0, padded, 0, report.Length);
        return padded;
    }

    private void WriteReportLocked(byte[] report)
    {
        _traceLogger?.LogTx(_deviceLabel, report);
        try
        {
            _stream.Write(report);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new IOException("HID Write failed; the device may have been disconnected.", ex);
        }
    }

    private void ReadLoop()
    {
        var readBuffer = new byte[_stream.MaxInputReportLength];
        CancellationToken ct = _readerCts.Token;

        while (!ct.IsCancellationRequested && Volatile.Read(ref _disposing) == 0)
        {
            int bytesRead;
            try
            {
                bytesRead = _stream.Read(readBuffer, 0, readBuffer.Length);
            }
            catch (TimeoutException)
            {
                continue;
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                break;
            }
            catch (IOException ex)
            {
                if (IsShuttingDown(ct))
                {
                    break;
                }

                HandleUnexpectedFault(ex);
                return;
            }

            if (bytesRead <= 0)
            {
                if (IsShuttingDown(ct))
                {
                    break;
                }

                HandleUnexpectedFault(new IOException("HID interrupt stream reached end-of-stream."));
                return;
            }

            // Always copy the received slice into a fresh array before matching or raising events
            // so subsequent reads can never race with async subscribers or awaiting callers.
            byte[] packet = readBuffer.AsSpan(0, bytesRead).ToArray();
            _traceLogger?.LogRx(_deviceLabel, packet);

            if (TryCompletePendingQuery(packet))
            {
                continue;
            }

            RaiseInputReportReceivedSafe(packet);
        }
    }

    private bool IsShuttingDown(CancellationToken ct) =>
        Volatile.Read(ref _disposing) != 0 || ct.IsCancellationRequested;

    private bool TryCompletePendingQuery(byte[] packet)
    {
        PendingResponse? pending;
        bool matched = false;
        Exception? matcherException = null;

        lock (_pendingGate)
        {
            pending = _pendingResponse;
            if (pending is null)
            {
                return false;
            }

            try
            {
                matched = pending.Matcher(packet);
            }
            catch (Exception ex)
            {
                matcherException = ex;
            }

            if (matched || matcherException is not null)
            {
                _pendingResponse = null;
            }
        }

        if (matcherException is not null)
        {
            pending.Completion.TrySetException(matcherException);
            return true;
        }

        if (matched)
        {
            pending.Completion.TrySetResult(packet);
            return true;
        }

        return false;
    }

    private void RaiseInputReportReceivedSafe(byte[] packet)
    {
        try
        {
            InputReportReceived?.Invoke(this, packet);
        }
        catch
        {
            // Never allow subscriber exceptions to kill the HID reader loop.
        }
    }

    private void HandleUnexpectedFault(Exception ex)
    {
        PendingResponse? pending;
        lock (_pendingGate)
        {
            pending = _pendingResponse;
            _pendingResponse = null;
        }

        var ioException = ex as IOException ?? new IOException("HID interrupt stream faulted.", ex);
        pending?.Completion.TrySetException(ioException);

        try
        {
            StreamFaulted?.Invoke(this, ioException);
        }
        catch
        {
            // Never allow subscriber exceptions to escape the background reader thread.
        }
    }

    private void CancelPendingQuery()
    {
        PendingResponse? pending;
        lock (_pendingGate)
        {
            pending = _pendingResponse;
            _pendingResponse = null;
        }

        pending?.Completion.TrySetCanceled();
    }
}
