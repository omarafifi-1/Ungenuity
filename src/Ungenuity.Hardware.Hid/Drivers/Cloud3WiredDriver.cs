using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Hardware.Hid.Drivers;

/// <summary>
/// USB HID driver for HyperX Cloud III Wired (VID 0x03F0, PID 0x089D, Usage 0x01C0:0x0001).
/// </summary>
public sealed class Cloud3WiredDriver : IHeadsetDriver, ISidetoneControl
{
    public const string DefaultDisplayName = "HyperX Cloud III Wired";
    public const HeadsetCapabilities SupportedCapabilities =
        HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel;

    private static readonly string TraceLabel = $"{DefaultDisplayName} (0x{Cloud3WiredPacketBuilder.ProductId:X4})";

    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly IHidFeatureTransport _transport;
    private readonly IHidTraceLogger? _traceLogger;
    private readonly TimeSpan _queryResponseDelay;
    private readonly CancellationTokenSource _disposeCts = new();

    private IHidFeatureStream? _stream;
    private bool _isConnected;
    private bool _shouldStayConnected;
    private bool _watcherSubscribed;
    private bool _disposed;

    public Cloud3WiredDriver(IHidTraceLogger? traceLogger = null)
        : this(
            new HidSharpFeatureTransport(),
            TimeSpan.FromMilliseconds(Cloud3WiredPacketBuilder.QueryResponseDelayMs),
            traceLogger)
    {
    }

    internal Cloud3WiredDriver(
        IHidFeatureTransport transport,
        TimeSpan queryResponseDelay,
        IHidTraceLogger? traceLogger = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _traceLogger = traceLogger;
        _queryResponseDelay = queryResponseDelay < TimeSpan.Zero
            ? throw new ArgumentOutOfRangeException(nameof(queryResponseDelay))
            : queryResponseDelay;
    }

    internal IHidTraceLogger? TraceLogger => _traceLogger;

    public string DisplayName => DefaultDisplayName;

    public HeadsetCapabilities Capabilities => SupportedCapabilities;

    public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;

    public SidetoneGainRange SidetoneGainRange => SidetoneGainRange.Cloud3WiredDefault;

    public HeadsetConnectionState ConnectionState => IsConnected
        ? HeadsetConnectionState.Connected
        : HeadsetConnectionState.Disconnected;

    public bool IsConnected => Volatile.Read(ref _isConnected);

    public ushort? VendorId => Cloud3WiredPacketBuilder.VendorId;

    public ushort? ProductId => Cloud3WiredPacketBuilder.ProductId;

    public event EventHandler<bool>? ConnectionChanged;

    public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        bool? notifyState = null;

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_stream is not null &&
                _transport.IsDevicePresent(
                    Cloud3WiredPacketBuilder.VendorId,
                    Cloud3WiredPacketBuilder.ProductId,
                    Cloud3WiredPacketBuilder.TargetUsagePage,
                    Cloud3WiredPacketBuilder.TargetUsage,
                    Cloud3WiredPacketBuilder.ReportLength,
                    _stream.DevicePath))
            {
                _shouldStayConnected = true;
                EnsureWatcherSubscribedLocked();
                notifyState = UpdateConnectedStateLocked(true);
                return;
            }

            CloseStreamLocked();

            if (!_transport.TryOpenFeatureStream(
                    Cloud3WiredPacketBuilder.VendorId,
                    Cloud3WiredPacketBuilder.ProductId,
                    Cloud3WiredPacketBuilder.TargetUsagePage,
                    Cloud3WiredPacketBuilder.TargetUsage,
                    Cloud3WiredPacketBuilder.ReportLength,
                    out var newStream))
            {
                notifyState = UpdateConnectedStateLocked(false);
                _traceLogger?.LogInfo(TraceLabel, "Connect failed: HID control interface not found or could not be opened.");
                throw new IOException(
                    $"HyperX Cloud III Wired HID control interface (VID 0x{Cloud3WiredPacketBuilder.VendorId:X4}, " +
                    $"PID 0x{Cloud3WiredPacketBuilder.ProductId:X4}, Usage 0x{Cloud3WiredPacketBuilder.TargetUsagePage:X4}:" +
                    $"0x{Cloud3WiredPacketBuilder.TargetUsage:X4}, {Cloud3WiredPacketBuilder.ReportLength}-byte Feature Report) " +
                    "was not found or could not be opened.");
            }

            _stream = newStream;
            _shouldStayConnected = true;
            EnsureWatcherSubscribedLocked();
            notifyState = UpdateConnectedStateLocked(true);
            _traceLogger?.LogInfo(TraceLabel, $"Connected ({newStream.DevicePath}).");
        }
        finally
        {
            _ioLock.Release();
            RaiseConnectionChanged(notifyState);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        bool? notifyState = null;
        var lockAcquired = false;

        try
        {
            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            _shouldStayConnected = false;
            UnsubscribeWatcherLocked();
            CloseStreamLocked();
            notifyState = UpdateConnectedStateLocked(false);
            if (notifyState == false)
            {
                _traceLogger?.LogInfo(TraceLabel, "Disconnected.");
            }
        }
        catch (ObjectDisposedException)
        {
            // Concurrent disposal already tore down the driver.
        }
        finally
        {
            if (lockAcquired)
            {
                _ioLock.Release();
            }

            RaiseConnectionChanged(notifyState);
        }
    }

    public async Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        bool? notifyDisconnected = null;
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var response = await ExecuteFeatureQueryLockedAsync(
                Cloud3WiredPacketBuilder.BuildGetSidetoneToggle(),
                cancellationToken).ConfigureAwait(false);

            return Cloud3WiredPacketBuilder.ParseSidetoneToggleResponse(response);
        }
        catch (IOException)
        {
            notifyDisconnected = HandleStreamFaultLocked();
            throw;
        }
        finally
        {
            _ioLock.Release();
            RaiseConnectionChanged(notifyDisconnected);
        }
    }

    public async Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        bool? notifyDisconnected = null;
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                var levelResponse = await ExecuteFeatureQueryLockedAsync(
                    Cloud3WiredPacketBuilder.BuildGetSidetoneLevel(),
                    cancellationToken).ConfigureAwait(false);

                byte rawGain = Cloud3WiredPacketBuilder.ParseSidetoneLevelRawResponse(levelResponse);
                if (!Cloud3WiredPacketBuilder.IsRawGainInRange(rawGain))
                {
                    ExecuteFeatureWriteLocked(Cloud3WiredPacketBuilder.BuildInitializeDefaultGain());
                    ExecuteFeatureWriteLocked(Cloud3WiredPacketBuilder.BuildSaveDefaultGain());
                }
            }

            ExecuteFeatureWriteLocked(Cloud3WiredPacketBuilder.BuildSetSidetoneToggle(enabled));
        }
        catch (IOException)
        {
            notifyDisconnected = HandleStreamFaultLocked();
            throw;
        }
        finally
        {
            _ioLock.Release();
            RaiseConnectionChanged(notifyDisconnected);
        }
    }

    /// <summary>
    /// Reads the raw hardware sidetone gain byte at buffer[2] (for diagnostics and out-of-range checks).
    /// </summary>
    public async Task<byte> GetSidetoneLevelRawAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        bool? notifyDisconnected = null;
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var response = await ExecuteFeatureQueryLockedAsync(
                Cloud3WiredPacketBuilder.BuildGetSidetoneLevel(),
                cancellationToken).ConfigureAwait(false);

            return Cloud3WiredPacketBuilder.ParseSidetoneLevelRawResponse(response);
        }
        catch (IOException)
        {
            notifyDisconnected = HandleStreamFaultLocked();
            throw;
        }
        finally
        {
            _ioLock.Release();
            RaiseConnectionChanged(notifyDisconnected);
        }
    }

    public async Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default)
    {
        byte rawGain = await GetSidetoneLevelRawAsync(cancellationToken).ConfigureAwait(false);
        return Cloud3WiredPacketBuilder.RawGainToPercent(rawGain);
    }

    public async Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        bool? notifyDisconnected = null;
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ExecuteFeatureWriteLocked(Cloud3WiredPacketBuilder.BuildSetSidetoneLevel(level));
        }
        catch (IOException)
        {
            notifyDisconnected = HandleStreamFaultLocked();
            throw;
        }
        finally
        {
            _ioLock.Release();
            RaiseConnectionChanged(notifyDisconnected);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();

        bool? notifyState = null;
        var lockAcquired = false;

        try
        {
            await _ioLock.WaitAsync().ConfigureAwait(false);
            lockAcquired = true;

            _shouldStayConnected = false;
            UnsubscribeWatcherLocked();
            CloseStreamLocked();
            notifyState = UpdateConnectedStateLocked(false);
            if (notifyState == false)
            {
                _traceLogger?.LogInfo(TraceLabel, "Disposed; disconnected.");
            }
        }
        catch (ObjectDisposedException)
        {
            // Already disposed concurrently.
        }
        finally
        {
            if (lockAcquired)
            {
                _ioLock.Release();
            }

            _disposeCts.Dispose();
            _ioLock.Dispose();
            RaiseConnectionChanged(notifyState);
        }
    }

    private void ExecuteFeatureWriteLocked(byte[] frame)
    {
        var stream = EnsureConnectedStreamLocked();
        _traceLogger?.LogTx(TraceLabel, frame);
        try
        {
            stream.SetFeature(frame);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new IOException("HID SetFeature failed; the headset may have been disconnected.", ex);
        }
    }

    private async Task<byte[]> ExecuteFeatureQueryLockedAsync(byte[] requestFrame, CancellationToken cancellationToken)
    {
        var stream = EnsureConnectedStreamLocked();
        _traceLogger?.LogTx(TraceLabel, requestFrame);
        try
        {
            stream.SetFeature(requestFrame);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new IOException("HID SetFeature request failed; the headset may have been disconnected.", ex);
        }

        if (_queryResponseDelay > TimeSpan.Zero)
        {
            await Task.Delay(_queryResponseDelay, cancellationToken).ConfigureAwait(false);
        }

        // Re-check stream after delay in case another teardown occurred while waiting.
        stream = EnsureConnectedStreamLocked();
        var response = Cloud3WiredPacketBuilder.CreateFeatureResponseBuffer();
        try
        {
            stream.GetFeature(response);
            _traceLogger?.LogRx(TraceLabel, response);
            return response;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new IOException("HID GetFeature failed; the headset may have been disconnected.", ex);
        }
    }

    private IHidFeatureStream EnsureConnectedStreamLocked()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_stream is null)
        {
            throw new InvalidOperationException("Headset driver is not connected. Call ConnectAsync() first.");
        }

        return _stream;
    }

    private void OnTransportDevicesChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(() => HandleDeviceListChangedAsync(_disposeCts.Token));
    }

    private async Task HandleDeviceListChangedAsync(CancellationToken cancellationToken)
    {
        bool? notifyState = null;
        var lockAcquired = false;

        try
        {
            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            if (_disposed || !_shouldStayConnected)
            {
                return;
            }

            if (_stream is not null)
            {
                bool stillPresent = _transport.IsDevicePresent(
                    Cloud3WiredPacketBuilder.VendorId,
                    Cloud3WiredPacketBuilder.ProductId,
                    Cloud3WiredPacketBuilder.TargetUsagePage,
                    Cloud3WiredPacketBuilder.TargetUsage,
                    Cloud3WiredPacketBuilder.ReportLength,
                    _stream.DevicePath);

                if (!stillPresent)
                {
                    CloseStreamLocked();
                    notifyState = UpdateConnectedStateLocked(false);
                    _traceLogger?.LogInfo(TraceLabel, "Device removed; disconnected.");
                }
            }
            else if (_transport.TryOpenFeatureStream(
                         Cloud3WiredPacketBuilder.VendorId,
                         Cloud3WiredPacketBuilder.ProductId,
                         Cloud3WiredPacketBuilder.TargetUsagePage,
                         Cloud3WiredPacketBuilder.TargetUsage,
                         Cloud3WiredPacketBuilder.ReportLength,
                         out var reconnectedStream))
            {
                _stream = reconnectedStream;
                notifyState = UpdateConnectedStateLocked(true);
                _traceLogger?.LogInfo(TraceLabel, $"Device reconnected ({reconnectedStream.DevicePath}).");
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Driver is being disposed; ignore shutdown race.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Keep watcher armed so a subsequent device-change event can retry reconnect safely.
            CloseStreamLocked();
            notifyState = UpdateConnectedStateLocked(false);
            _traceLogger?.LogInfo(TraceLabel, $"HID reconnect failed ({ex.Message}); disconnected.");
        }
        finally
        {
            if (lockAcquired)
            {
                _ioLock.Release();
            }

            RaiseConnectionChanged(notifyState);
        }
    }

    private bool? HandleStreamFaultLocked()
    {
        CloseStreamLocked();
        _traceLogger?.LogInfo(TraceLabel, "HID stream faulted; disconnected.");
        return UpdateConnectedStateLocked(false);
    }

    private void EnsureWatcherSubscribedLocked()
    {
        if (!_watcherSubscribed)
        {
            _transport.DevicesChanged += OnTransportDevicesChanged;
            _watcherSubscribed = true;
        }
    }

    private void UnsubscribeWatcherLocked()
    {
        if (_watcherSubscribed)
        {
            _transport.DevicesChanged -= OnTransportDevicesChanged;
            _watcherSubscribed = false;
        }
    }

    private void CloseStreamLocked()
    {
        if (_stream is null)
        {
            return;
        }

        try
        {
            _stream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Ignore errors while tearing down a disconnected HID handle.
        }
        finally
        {
            _stream = null;
        }
    }

    private bool? UpdateConnectedStateLocked(bool connected)
    {
        bool previous = Volatile.Read(ref _isConnected);
        Volatile.Write(ref _isConnected, connected);
        return previous != connected ? connected : null;
    }

    private void RaiseConnectionChanged(bool? newState)
    {
        if (newState.HasValue)
        {
            ConnectionChanged?.Invoke(this, newState.Value);
            ConnectionStateChanged?.Invoke(
                this,
                newState.Value ? HeadsetConnectionState.Connected : HeadsetConnectionState.Disconnected);
        }
    }
}
