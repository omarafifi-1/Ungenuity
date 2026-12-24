using System.Collections.Concurrent;
using System.Diagnostics;
using Ungenuity.Core.Interfaces;
using Ungenuity.Hardware.Hid.Protocols;

namespace Ungenuity.Hardware.Hid.Transport;

/// <summary>
/// Serializes all reads, mandatory 0x06 pre-reads, and output report writes for the Kingston
/// HyperX Cloud II Wireless (0x0951:0x1718) onto a single dedicated background I/O thread.
/// </summary>
internal sealed class KingstonHidSession : IAsyncDisposable
{
    public static readonly TimeSpan DefaultReadSliceTimeout = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan DefaultWritePacingDelay = TimeSpan.FromMilliseconds(100);

    private sealed class QueuedQuery(
        byte[] request,
        Func<ReadOnlyMemory<byte>, bool>? responseMatcher,
        TimeSpan timeout,
        string operationName,
        CancellationToken cancellationToken)
    {
        public byte[] Request { get; } = request;
        public Func<ReadOnlyMemory<byte>, bool>? ResponseMatcher { get; } = responseMatcher;
        public TimeSpan Timeout { get; } = timeout;
        public string OperationName { get; } = operationName;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public TaskCompletionSource<byte[]> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly IKingstonHidDevice _device;
    private readonly IHidTraceLogger? _traceLogger;
    private readonly string _deviceLabel;
    private readonly int _readSliceTimeoutMs;
    private readonly TimeSpan _writePacingDelay;
    private readonly ConcurrentQueue<QueuedQuery> _queryQueue = new();
    private readonly CancellationTokenSource _loopCts = new();
    private readonly TaskCompletionSource _ioLoopCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _ioThread;

    private long _lastWriteTimestamp;
    private int _disposing;
    private int _faulted;

    public KingstonHidSession(
        IKingstonHidDevice device,
        IHidTraceLogger? traceLogger = null,
        string? deviceLabel = null,
        TimeSpan? readSliceTimeout = null,
        TimeSpan? writePacingDelay = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _traceLogger = traceLogger;
        _deviceLabel = string.IsNullOrWhiteSpace(deviceLabel) ? "Kingston HID" : deviceLabel.Trim();

        TimeSpan resolvedSlice = readSliceTimeout ?? DefaultReadSliceTimeout;
        if (resolvedSlice <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(readSliceTimeout));
        }

        TimeSpan resolvedPacing = writePacingDelay ?? DefaultWritePacingDelay;
        if (resolvedPacing < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(writePacingDelay));
        }

        _readSliceTimeoutMs = Math.Max(1, (int)Math.Ceiling(resolvedSlice.TotalMilliseconds));
        _writePacingDelay = resolvedPacing;

        _ioThread = new Thread(RunIoLoop)
        {
            IsBackground = true,
            Name = "Ungenuity.KingstonHidIo",
        };
        _ioThread.Start();
    }

    public string DevicePath => _device.DevicePath;

    public event EventHandler<ReadOnlyMemory<byte>>? InputReportReceived;

    public event EventHandler<Exception>? StreamFaulted;

    public Task SendAsync(
        byte[] outputReport,
        CancellationToken cancellationToken = default,
        string? operationName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);
        ArgumentNullException.ThrowIfNull(outputReport);

        if (outputReport.Length == 0 || outputReport.Length > _device.OutputReportLength)
        {
            throw new ArgumentException(
                $"HID output report length {outputReport.Length} must be between 1 and {_device.OutputReportLength} bytes.",
                nameof(outputReport));
        }

        if (Volatile.Read(ref _faulted) != 0)
        {
            return Task.FromException(new IOException("Kingston HID session has faulted."));
        }

        cancellationToken.ThrowIfCancellationRequested();

        byte[] payload = outputReport.Length == _device.OutputReportLength
            ? outputReport.ToArray()
            : PadReport(outputReport, _device.OutputReportLength);

        var query = new QueuedQuery(
            payload,
            responseMatcher: null,
            Timeout.InfiniteTimeSpan,
            operationName ?? $"Send 0x{payload[0]:X2}",
            cancellationToken);

        _queryQueue.Enqueue(query);
        return WaitForQueryAsync(query, cancellationToken);
    }

    public Task<byte[]> QueryAsync(
        byte[] requestReport,
        Func<ReadOnlyMemory<byte>, bool> responseMatcher,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        string? operationName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);
        ArgumentNullException.ThrowIfNull(requestReport);
        ArgumentNullException.ThrowIfNull(responseMatcher);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        if (requestReport.Length == 0 || requestReport.Length > _device.OutputReportLength)
        {
            throw new ArgumentException(
                $"HID output report length {requestReport.Length} must be between 1 and {_device.OutputReportLength} bytes.",
                nameof(requestReport));
        }

        if (Volatile.Read(ref _faulted) != 0)
        {
            return Task.FromException<byte[]>(new IOException("Kingston HID session has faulted."));
        }

        cancellationToken.ThrowIfCancellationRequested();

        byte[] payload = requestReport.Length == _device.OutputReportLength
            ? requestReport.ToArray()
            : PadReport(requestReport, _device.OutputReportLength);

        var query = new QueuedQuery(
            payload,
            responseMatcher,
            timeout,
            operationName ?? $"Query 0x{payload[0]:X2}",
            cancellationToken);

        _queryQueue.Enqueue(query);
        return WaitForQueryAsync(query, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposing, 1) != 0)
        {
            return;
        }

        _loopCts.Cancel();
        DrainPendingQueriesCanceled();
        _device.CancelPendingRead();

        try
        {
            await _ioLoopCompletion.Task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
        {
            // Expected during teardown.
        }

        try
        {
            _device.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Ignore teardown errors on already-closed devices.
        }

        _loopCts.Dispose();
    }

    private static async Task<byte[]> WaitForQueryAsync(QueuedQuery query, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            return await query.Completion.Task.ConfigureAwait(false);
        }

        using CancellationTokenRegistration reg = cancellationToken.Register(
            static state => ((QueuedQuery)state!).Completion.TrySetCanceled(),
            query);

        return await query.Completion.Task.ConfigureAwait(false);
    }

    private static byte[] PadReport(byte[] source, int length)
    {
        var padded = new byte[length];
        Buffer.BlockCopy(source, 0, padded, 0, source.Length);
        return padded;
    }

    private void RunIoLoop()
    {
        var readBuffer = new byte[_device.InputReportLength];
        CancellationToken ct = _loopCts.Token;

        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _disposing) == 0)
            {
                if (_queryQueue.TryDequeue(out QueuedQuery? query))
                {
                    if (!ExecuteQueuedQuery(query, readBuffer, ct))
                    {
                        return;
                    }

                    continue;
                }

                KingstonReadResult idleRead = _device.ReadSlice(readBuffer, _readSliceTimeoutMs);
                if (idleRead.Status == KingstonReadStatus.Completed && idleRead.BytesRead > 0)
                {
                    byte[] packet = readBuffer.AsSpan(0, idleRead.BytesRead).ToArray();
                    _traceLogger?.LogRx(_deviceLabel, packet);
                    RaiseInputReportReceivedSafe(packet);
                    continue;
                }

                if (idleRead.Status == KingstonReadStatus.Timeout)
                {
                    continue;
                }

                if (IsShuttingDown(ct))
                {
                    break;
                }

                FaultSession(CreateReadIoException(idleRead));
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Clean shutdown.
        }
        catch (Exception ex)
        {
            if (!IsShuttingDown(ct))
            {
                FaultSession(ex as IOException ?? new IOException("Kingston HID I/O loop failed.", ex));
            }
        }
        finally
        {
            DrainPendingQueriesCanceled();
            _ioLoopCompletion.TrySetResult();
        }
    }

    private bool ExecuteQueuedQuery(QueuedQuery query, byte[] readBuffer, CancellationToken ct)
    {
        if (query.CancellationToken.IsCancellationRequested || query.Completion.Task.IsCompleted)
        {
            query.Completion.TrySetCanceled();
            return true;
        }

        // Enforce write pacing since the previous outbound report while continuing to drain RX.
        if (!WaitForWritePacing(readBuffer, ct, out IOException? pacingFault))
        {
            if (pacingFault is not null)
            {
                query.Completion.TrySetException(pacingFault);
                FaultSession(pacingFault);
            }
            else
            {
                query.Completion.TrySetCanceled();
            }

            return false;
        }

        if (query.CancellationToken.IsCancellationRequested || query.Completion.Task.IsCompleted)
        {
            query.Completion.TrySetCanceled();
            return true;
        }

        if (_device.RequiresPreReadBeforeWrite)
        {
            bool preReadOk = _device.TryPreReadInputReport(
                Cloud2WirelessKingstonProtocol.PreReadInputReportId,
                out byte[]? preReadReport,
                out int preReadErr);

            if (preReadOk)
            {
                _traceLogger?.LogInfo(
                    _deviceLabel,
                    $"Pre-read HidD_GetInputReport(0x{Cloud2WirelessKingstonProtocol.PreReadInputReportId:X2}) OK ({preReadReport?.Length ?? 0}B).");
            }
            else
            {
                _traceLogger?.LogInfo(
                    _deviceLabel,
                    $"Pre-read HidD_GetInputReport(0x{Cloud2WirelessKingstonProtocol.PreReadInputReportId:X2}) failed (Win32 Error {preReadErr}).");
            }
        }

        _traceLogger?.LogTx(_deviceLabel, query.Request);
        KingstonWriteResult writeResult = _device.WriteOutputReport(query.Request);
        Volatile.Write(ref _lastWriteTimestamp, Stopwatch.GetTimestamp());

        if (writeResult.Status == KingstonWriteStatus.GenFailure)
        {
            string message =
                $"{query.OperationName}: HidD_SetOutputReport rejected with Win32 Error {writeResult.Win32Error} (ERROR_GEN_FAILURE); continuing.";
            _traceLogger?.LogInfo(_deviceLabel, message);
            query.Completion.TrySetException(new KingstonWriteRejectedException(writeResult.Win32Error, message));
            return true;
        }

        if (writeResult.Status == KingstonWriteStatus.FatalError)
        {
            IOException ioEx = CreateWriteIoException(writeResult);
            query.Completion.TrySetException(ioEx);
            if (!IsShuttingDown(ct))
            {
                FaultSession(ioEx);
            }

            return false;
        }

        if (query.ResponseMatcher is null)
        {
            query.Completion.TrySetResult([]);
            return true;
        }

        long deadline = Stopwatch.GetTimestamp() + (long)(query.Timeout.TotalSeconds * Stopwatch.Frequency);
        while (!IsShuttingDown(ct))
        {
            if (query.CancellationToken.IsCancellationRequested || query.Completion.Task.IsCompleted)
            {
                query.Completion.TrySetCanceled();
                return true;
            }

            long remainingTicks = deadline - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0)
            {
                _traceLogger?.LogTimeout(_deviceLabel, query.OperationName, query.Timeout);
                query.Completion.TrySetException(
                    new TimeoutException($"{query.OperationName} timed out after {query.Timeout.TotalMilliseconds:F0} ms."));
                return true;
            }

            int remainingMs = Math.Max(1, (int)Math.Ceiling(remainingTicks * 1000.0 / Stopwatch.Frequency));
            int sliceMs = Math.Min(_readSliceTimeoutMs, remainingMs);

            KingstonReadResult readResult = _device.ReadSlice(readBuffer, sliceMs);
            if (readResult.Status == KingstonReadStatus.Timeout)
            {
                continue;
            }

            if (readResult.Status == KingstonReadStatus.Error)
            {
                if (IsShuttingDown(ct))
                {
                    query.Completion.TrySetCanceled();
                    return false;
                }

                IOException ioEx = CreateReadIoException(readResult);
                query.Completion.TrySetException(ioEx);
                FaultSession(ioEx);
                return false;
            }

            if (readResult.BytesRead <= 0)
            {
                continue;
            }

            byte[] packet = readBuffer.AsSpan(0, readResult.BytesRead).ToArray();
            _traceLogger?.LogRx(_deviceLabel, packet);

            bool matched;
            try
            {
                matched = query.ResponseMatcher(packet);
            }
            catch (Exception ex)
            {
                query.Completion.TrySetException(ex);
                return true;
            }

            if (matched)
            {
                query.Completion.TrySetResult(packet);
                return true;
            }

            // Unsolicited or unrelated report arrived during the query; still dispatch it.
            RaiseInputReportReceivedSafe(packet);
        }

        query.Completion.TrySetCanceled();
        return false;
    }

    private bool WaitForWritePacing(byte[] readBuffer, CancellationToken ct, out IOException? fault)
    {
        fault = null;
        if (_writePacingDelay <= TimeSpan.Zero)
        {
            return !IsShuttingDown(ct);
        }

        long lastWrite = Volatile.Read(ref _lastWriteTimestamp);
        if (lastWrite == 0)
        {
            return !IsShuttingDown(ct);
        }

        long pacingTicks = (long)(_writePacingDelay.TotalSeconds * Stopwatch.Frequency);
        long targetTimestamp = lastWrite + pacingTicks;

        while (!IsShuttingDown(ct))
        {
            long remainingTicks = targetTimestamp - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0)
            {
                return true;
            }

            int remainingMs = Math.Max(1, (int)Math.Ceiling(remainingTicks * 1000.0 / Stopwatch.Frequency));
            int sliceMs = Math.Min(_readSliceTimeoutMs, remainingMs);

            KingstonReadResult slice = _device.ReadSlice(readBuffer, sliceMs);
            if (slice.Status == KingstonReadStatus.Completed && slice.BytesRead > 0)
            {
                byte[] packet = readBuffer.AsSpan(0, slice.BytesRead).ToArray();
                _traceLogger?.LogRx(_deviceLabel, packet);
                RaiseInputReportReceivedSafe(packet);
            }
            else if (slice.Status == KingstonReadStatus.Error && !IsShuttingDown(ct))
            {
                fault = CreateReadIoException(slice);
                return false;
            }
        }

        return false;
    }

    private bool IsShuttingDown(CancellationToken ct) =>
        Volatile.Read(ref _disposing) != 0 || ct.IsCancellationRequested;

    private void RaiseInputReportReceivedSafe(byte[] packet)
    {
        try
        {
            InputReportReceived?.Invoke(this, packet);
        }
        catch
        {
            // Never allow subscriber exceptions to kill the HID I/O thread.
        }
    }

    private void FaultSession(IOException ex)
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0)
        {
            return;
        }

        while (_queryQueue.TryDequeue(out QueuedQuery? queued))
        {
            queued.Completion.TrySetException(ex);
        }

        try
        {
            StreamFaulted?.Invoke(this, ex);
        }
        catch
        {
            // Never allow subscriber exceptions to escape the I/O thread.
        }
    }

    private void DrainPendingQueriesCanceled()
    {
        while (_queryQueue.TryDequeue(out QueuedQuery? queued))
        {
            queued.Completion.TrySetCanceled();
        }
    }

    private static IOException CreateReadIoException(KingstonReadResult result) =>
        result.Error as IOException
        ?? new IOException(
            result.Win32Error != 0
                ? $"Kingston HID ReadFile failed with Win32 Error {result.Win32Error}."
                : "Kingston HID ReadFile failed.",
            result.Error);

    private static IOException CreateWriteIoException(KingstonWriteResult result) =>
        result.Error as IOException
        ?? new IOException(
            result.Win32Error != 0
                ? $"Kingston HID HidD_SetOutputReport failed with Win32 Error {result.Win32Error}."
                : "Kingston HID write failed.",
            result.Error);
}
