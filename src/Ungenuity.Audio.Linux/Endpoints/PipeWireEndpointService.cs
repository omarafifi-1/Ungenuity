using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Ungenuity.Audio.Linux.Process;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux.Endpoints;

public sealed class PipeWireEndpointService : IAudioEndpointService
{
    public const string PwDumpExecutable = "pw-dump";
    public const string WpctlExecutable = "wpctl";
    public const string PwCatExecutable = "pw-cat";
    private const float VolumeChangeEpsilon = 0.001f;
    private const long PeakStaleTimeoutMs = 300;
    private const int MaxMonitorFrameChars = 4 * 1024 * 1024;
    private static readonly TimeSpan DefaultMonitorDebounceDelay = TimeSpan.FromMilliseconds(150);

    private readonly ILinuxProcessRunner _processRunner;
    private readonly bool _enableMonitoring;
    private readonly TimeSpan _monitorDebounceDelay;
    private readonly ConcurrentDictionary<string, int> _nodeIdsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (float? Volume, bool? Muted)> _nodePropsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, byte> _knownRelevantObjectIds = new();
    private readonly ConcurrentDictionary<string, MuteWriteCoalescer> _muteCoalescers = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _monitorGate = new(), _monitorRefreshGate = new(), _graphQueryGate = new(), _micMeterGate = new(), _stateGate = new();

    private Task<PipeWireGraphSnapshot>? _inFlightGraphQueryTask;
    private bool _monitorRefreshRunning, _monitorRefreshDirty, _monitorStartAttempted;
    private HeadsetAudioTarget _audioTarget;
    private string? _resolvedPlaybackNodeName, _resolvedCaptureNodeName, _lastHardwareTopologySignature, _meteredCaptureNodeName;
    private (float Volume, bool Muted)? _lastPlaybackState, _lastCaptureState;
    private IManagedLinuxProcess? _monitorProcess, _micMeterProcess;
    private CancellationTokenSource? _monitorCts, _micMeterCts;
    private volatile bool _micMeteringRequested;
    private int _micPeakBits, _disposedFlag;
    private long _lastMicFrameTicks;

    public PipeWireEndpointService(
        ILinuxProcessRunner? processRunner = null,
        HeadsetAudioTarget? initialAudioTarget = null,
        bool enableMonitoring = true,
        TimeSpan? monitorDebounceDelay = null)
    {
        _processRunner = processRunner ?? new LinuxProcessRunner();
        _audioTarget = initialAudioTarget ?? HeadsetAudioTarget.Cloud3Wired;
        _enableMonitoring = enableMonitoring;
        _monitorDebounceDelay = monitorDebounceDelay ?? DefaultMonitorDebounceDelay;
    }

    public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
    public event EventHandler? EndpointsChanged;
    private bool IsDisposed => Volatile.Read(ref _disposedFlag) != 0;

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(audioTarget);
        lock (_stateGate)
        {
            _audioTarget = audioTarget;
            _resolvedPlaybackNodeName = _resolvedCaptureNodeName = null;
            _lastPlaybackState = _lastCaptureState = null;
        }
    }

    public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) => GetEndpointsAsync(false, cancellationToken);
    public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) => GetEndpointsAsync(true, cancellationToken);
    public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) => FindHeadsetEndpointAsync(false, cancellationToken);
    public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) => FindHeadsetEndpointAsync(true, cancellationToken);

    public async Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default) =>
        (await ReadEndpointStateAsync(endpointId, needVolume: true, cancellationToken).ConfigureAwait(false)).Volume;

    public async Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default) =>
        (await ReadEndpointStateAsync(endpointId, needVolume: false, cancellationToken).ConfigureAwait(false)).Muted;

    public async Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        string trimmed = endpointId.Trim();
        float clamped = Math.Clamp(volumeScalar, 0.0f, 1.0f);
        int nodeId = await ResolveWpctlNodeIdAsync(trimmed, cancellationToken).ConfigureAwait(false);
        await RunProcessAsync(WpctlExecutable, ["set-volume", nodeId.ToString(CultureInfo.InvariantCulture), clamped.ToString("0.000", CultureInfo.InvariantCulture)], $"setting volume for '{trimmed}'", cancellationToken).ConfigureAwait(false);
        UpdateCachedNodeProps(trimmed, clamped, null);
        UpdateTrackedState(trimmed, clamped, null);
    }

    public async Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        string trimmed = endpointId.Trim();
        UpdateCachedNodeProps(trimmed, null, muted);
        UpdateTrackedState(trimmed, null, muted);

        MuteWriteCoalescer c = _muteCoalescers.GetOrAdd(trimmed, static _ => new MuteWriteCoalescer());
        Task flushTask;
        lock (c.Gate)
        {
            c.DesiredMute = muted; c.HasPending = true;
            if (c.FlushTask is null || c.FlushTask.IsCompleted) { c.IsInFlight = true; c.FlushTask = FlushMuteWritesAsync(trimmed, c); }
            flushTask = c.FlushTask;
        }
        await flushTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool?> GetCaptureMuteAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return await ResolveCaptureEndpointIdAsync(cancellationToken).ConfigureAwait(false) is { } id
            ? await GetMuteAsync(id, cancellationToken).ConfigureAwait(false) : null;
    }

    public async Task SetCaptureMuteAsync(bool muted, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (await ResolveCaptureEndpointIdAsync(cancellationToken).ConfigureAwait(false) is { } id)
            await SetMuteAsync(id, muted, cancellationToken).ConfigureAwait(false);
    }

    public float GetPeakLevel(string endpointId)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(endpointId)) return 0.0f;
        string? active;
        lock (_micMeterGate) active = _meteredCaptureNodeName;
        return active is not null && string.Equals(active, endpointId, StringComparison.OrdinalIgnoreCase) ? GetHeadsetMicPeakLevel() : 0.0f;
    }

    public float GetHeadsetMicPeakLevel()
    {
        if (IsDisposed || !_micMeteringRequested) return 0.0f;
        long last = Volatile.Read(ref _lastMicFrameTicks);
        if (last == 0 || Environment.TickCount64 - last > PeakStaleTimeoutMs) return 0.0f;
        float peak = BitConverter.Int32BitsToSingle(Volatile.Read(ref _micPeakBits));
        return float.IsNaN(peak) || float.IsInfinity(peak) ? 0.0f : Math.Clamp(peak, 0.0f, 1.0f);
    }

    public void StartMicMetering() { if (!IsDisposed) { _micMeteringRequested = true; RestartMicMeterProcessIfRequested(); } }

    public void StopMicMetering()
    {
        _micMeteringRequested = false;
        Volatile.Write(ref _micPeakBits, 0);
        Volatile.Write(ref _lastMicFrameTicks, 0);
        StopManagedField(_micMeterGate, ref _micMeterProcess, ref _micMeterCts, clearMeteredNode: true);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0) return;
        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }
        StopMicMetering();
        StopManagedField(_monitorGate, ref _monitorProcess, ref _monitorCts, clearMeteredNode: false);
    }

    internal async Task<int?> TryResolveNodeIdAsync(string nodeName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(nodeName)) return null;
        if (_nodeIdsByName.TryGetValue(nodeName, out int cached)) return cached;
        try { await QueryGraphAsync(cancellationToken).ConfigureAwait(false); } catch (AudioBackendException) { return null; }
        return _nodeIdsByName.TryGetValue(nodeName, out int refreshed) ? refreshed : null;
    }

    internal static float ComputeFloat32Peak(ReadOnlySpan<byte> buffer)
    {
        float peak = 0.0f;
        for (int i = 0; i < buffer.Length / sizeof(float); i++)
        {
            float s = BinaryPrimitives.ReadSingleLittleEndian(buffer.Slice(i * sizeof(float), sizeof(float)));
            if (!float.IsNaN(s) && !float.IsInfinity(s) && MathF.Abs(s) > peak) peak = MathF.Abs(s);
        }
        return Math.Clamp(peak, 0.0f, 1.0f);
    }

    private async Task<IReadOnlyList<AudioEndpointInfo>> GetEndpointsAsync(bool isCapture, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        PipeWireGraphSnapshot snapshot = await QueryGraphAsync(ct).ConfigureAwait(false);
        return snapshot.Nodes.Where(n => !n.IsUngenuityVirtualNode && (isCapture ? n.IsAudioSource : n.IsAudioSink)).Select(static n => n.ToAudioEndpointInfo()).ToArray();
    }

    private async Task<AudioEndpointInfo?> FindHeadsetEndpointAsync(bool isCapture, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        PipeWireGraphSnapshot snapshot = await QueryGraphAsync(ct).ConfigureAwait(false);
        HeadsetAudioTarget target;
        lock (_stateGate) target = _audioTarget;
        PipeWireNodeInfo? match = PipeWireHeadsetMatcher.FindBestMatch(snapshot.Nodes, target, isCapture);

        string? prevCapture = null;
        lock (_stateGate)
        {
            if (isCapture)
            {
                prevCapture = _resolvedCaptureNodeName;
                if (!string.Equals(prevCapture, match?.Name, StringComparison.OrdinalIgnoreCase)) _lastCaptureState = null;
                _resolvedCaptureNodeName = match?.Name;
            }
            else
            {
                if (!string.Equals(_resolvedPlaybackNodeName, match?.Name, StringComparison.OrdinalIgnoreCase)) _lastPlaybackState = null;
                _resolvedPlaybackNodeName = match?.Name;
            }
        }
        if (isCapture && _micMeteringRequested && !string.Equals(prevCapture, match?.Name, StringComparison.OrdinalIgnoreCase))
            RestartMicMeterProcessIfRequested();
        return match?.ToAudioEndpointInfo();
    }

    private async Task<(float Volume, bool Muted)> ReadEndpointStateAsync(string endpointId, bool needVolume, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        string trimmed = endpointId.Trim();
        if (_nodeIdsByName.IsEmpty && !IsNumericNodeId(trimmed)) await QueryGraphAsync(ct).ConfigureAwait(false);

        if (_nodePropsByName.TryGetValue(trimmed, out (float? Volume, bool? Muted) props) && (needVolume ? props.Volume.HasValue : props.Muted.HasValue))
        {
            UpdateTrackedState(trimmed, props.Volume, props.Muted);
            return (props.Volume ?? 1.0f, props.Muted ?? false);
        }

        (float volume, bool muted) = await QueryWpctlVolumeAsync(trimmed, ct).ConfigureAwait(false);
        UpdateTrackedState(trimmed, volume, muted);
        return (volume, muted);
    }

    private async Task<string?> ResolveCaptureEndpointIdAsync(CancellationToken ct)
    {
        string? cached;
        lock (_stateGate) cached = _resolvedCaptureNodeName;
        return !string.IsNullOrWhiteSpace(cached) && _nodeIdsByName.ContainsKey(cached)
            ? cached
            : (await FindHeadsetEndpointAsync(true, ct).ConfigureAwait(false))?.Id;
    }

    private async Task<PipeWireGraphSnapshot> QueryGraphAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        TaskCompletionSource<PipeWireGraphSnapshot>? owner = null;
        Task<PipeWireGraphSnapshot> shared;
        lock (_graphQueryGate)
        {
            if (_inFlightGraphQueryTask is { IsCompleted: false } inFlight)
            {
                shared = inFlight;
            }
            else
            {
                owner = new(TaskCreationOptions.RunContinuationsAsynchronously);
                shared = _inFlightGraphQueryTask = owner.Task;
            }
        }

        if (owner is not null)
        {
            _ = Task.Run(async () =>
            {
                PipeWireGraphSnapshot? snapshot = null;
                Exception? failure = null;
                try
                {
                    LinuxProcessResult result = await RunProcessAsync(PwDumpExecutable, [], "running pw-dump", _disposeCts.Token).ConfigureAwait(false);
                    snapshot = PipeWireDumpParser.Parse(result.StandardOutput);
                    UpdateNodeCache(snapshot);
                    EnsureMonitorStarted();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    lock (_graphQueryGate)
                    {
                        if (ReferenceEquals(_inFlightGraphQueryTask, owner.Task))
                        {
                            _inFlightGraphQueryTask = null;
                        }
                    }
                }

                if (failure is not null)
                {
                    owner.TrySetException(failure);
                }
                else
                {
                    owner.TrySetResult(snapshot!);
                }
            });
        }
        return await shared.WaitAsync(ct).ConfigureAwait(false);
    }

    private void UpdateNodeCache(PipeWireGraphSnapshot snapshot)
    {
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<int>();
        foreach (PipeWireDeviceInfo d in snapshot.Devices) { _knownRelevantObjectIds[d.Id] = 0; seenIds.Add(d.Id); }
        foreach (PipeWireNodeInfo n in snapshot.Nodes)
        {
            _nodeIdsByName[n.Name] = n.Id;
            seenNames.Add(n.Name);
            bool inFlight = IsMuteWriteInFlight(n.Name);
            _nodePropsByName.AddOrUpdate(n.Name, _ => (n.VolumeScalar, n.IsMuted), (_, ex) => (n.VolumeScalar ?? ex.Volume, inFlight ? ex.Muted : (n.IsMuted ?? ex.Muted)));
            if (!n.IsUngenuityVirtualNode && (n.IsAudioSink || n.IsAudioSource)) { _knownRelevantObjectIds[n.Id] = 0; seenIds.Add(n.Id); }
        }
        foreach (string key in _nodeIdsByName.Keys)
            if (!seenNames.Contains(key)) { _nodeIdsByName.TryRemove(key, out _); _nodePropsByName.TryRemove(key, out _); }
        foreach (int id in _knownRelevantObjectIds.Keys) if (!seenIds.Contains(id)) _knownRelevantObjectIds.TryRemove(id, out _);
        lock (_stateGate) _lastHardwareTopologySignature ??= BuildHardwareTopologySignature(snapshot);
    }

    private async Task FlushMuteWritesAsync(string endpointKey, MuteWriteCoalescer c)
    {
        while (true)
        {
            bool target;
            lock (c.Gate)
            {
                if (!c.HasPending || IsDisposed) { c.IsInFlight = false; c.FlushTask = null; return; }
                target = c.DesiredMute; c.HasPending = false; c.IsInFlight = true;
            }
            try
            {
                int id = await ResolveWpctlNodeIdAsync(endpointKey, _disposeCts.Token).ConfigureAwait(false);
                try { await RunProcessAsync(WpctlExecutable, ["set-mute", id.ToString(CultureInfo.InvariantCulture), target ? "1" : "0"], $"setting mute for '{endpointKey}'", _disposeCts.Token).ConfigureAwait(false); }
                catch (AudioBackendException) when (!IsNumericNodeId(endpointKey))
                {
                    await QueryGraphAsync(_disposeCts.Token).ConfigureAwait(false);
                    if (_nodeIdsByName.TryGetValue(endpointKey, out int newId) && newId != id)
                        await RunProcessAsync(WpctlExecutable, ["set-mute", newId.ToString(CultureInfo.InvariantCulture), target ? "1" : "0"], $"setting mute for '{endpointKey}'", _disposeCts.Token).ConfigureAwait(false);
                    else throw;
                }
            }
            catch
            {
                lock (c.Gate) { if (!c.HasPending || IsDisposed) { c.IsInFlight = false; c.FlushTask = null; throw; } }
            }
        }
    }

    private bool IsMuteWriteInFlight(string key) => _muteCoalescers.TryGetValue(key, out MuteWriteCoalescer? c) && c.IsInFlight;
    private static bool IsNumericNodeId(string id) => int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

    private void UpdateCachedNodeProps(string id, float? volume, bool? muted)
    {
        if (_nodePropsByName.TryGetValue(id, out (float? Volume, bool? Muted) ex))
            _nodePropsByName[id] = (ex.Volume.HasValue && volume.HasValue ? volume : ex.Volume, ex.Muted.HasValue && muted.HasValue ? muted : ex.Muted);
    }

    private async Task<int> ResolveWpctlNodeIdAsync(string endpointId, CancellationToken ct)
    {
        string trimmed = endpointId.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num)) return num;
        if (_nodeIdsByName.TryGetValue(trimmed, out int cached)) return cached;
        await QueryGraphAsync(ct).ConfigureAwait(false);
        return _nodeIdsByName.TryGetValue(trimmed, out int refreshed) ? refreshed : throw new AudioBackendException($"PipeWire endpoint '{endpointId}' was not found.");
    }

    private async Task<(float Volume, bool Muted)> QueryWpctlVolumeAsync(string endpointId, CancellationToken ct)
    {
        int id = await ResolveWpctlNodeIdAsync(endpointId, ct).ConfigureAwait(false);
        return PipeWireDumpParser.ParseWpctlVolume((await RunProcessAsync(WpctlExecutable, ["get-volume", id.ToString(CultureInfo.InvariantCulture)], $"reading volume for '{endpointId}'", ct).ConfigureAwait(false)).StandardOutput);
    }

    private async Task<LinuxProcessResult> RunProcessAsync(string exeName, IReadOnlyList<string> args, string op, CancellationToken ct)
    {
        string exe = _processRunner.FindExecutable(exeName) ?? exeName;
        LinuxProcessResult r;
        try { r = await _processRunner.RunAsync(exe, args, timeout: null, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or TimeoutException) { throw new AudioBackendException($"Failed to execute '{exe}' while {op}: {ex.Message}", ex); }
        if (r.ExitCode == 0) return r;
        string details = !string.IsNullOrWhiteSpace(r.StandardError) ? r.StandardError.Trim() : r.StandardOutput.Trim();
        throw new AudioBackendException(string.IsNullOrWhiteSpace(details) ? $"{exeName} exited with code {r.ExitCode} while {op}." : $"{exeName} exited with code {r.ExitCode} while {op}: {details}", errorCode: r.ExitCode);
    }

    private void RestartMicMeterProcessIfRequested()
    {
        StopManagedField(_micMeterGate, ref _micMeterProcess, ref _micMeterCts, clearMeteredNode: true);
        if (IsDisposed || !_micMeteringRequested) return;
        string? capture;
        lock (_stateGate) capture = _resolvedCaptureNodeName;
        if (string.IsNullOrWhiteSpace(capture)) return;

        IManagedLinuxProcess? proc = null; CancellationTokenSource? cts = null;
        try
        {
            proc = _processRunner.StartManaged(_processRunner.FindExecutable(PwCatExecutable) ?? PwCatExecutable, ["--record", "--target", capture, "--format", "f32", "--rate", "48000", "--channels", "1", "-"], redirectStandardOutput: true, redirectStandardError: false);
            if (proc.StandardOutputStream is not { } stdout) { StopManaged(proc, null); return; }
            cts = new CancellationTokenSource();
            _ = Task.Run(() => ReadMicMeterStreamAsync(stdout, cts.Token), cts.Token);
            lock (_micMeterGate)
            {
                if (IsDisposed || !_micMeteringRequested) { StopManaged(proc, cts); return; }
                _micMeterProcess = proc; _micMeterCts = cts; _meteredCaptureNodeName = capture;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { StopManaged(proc, cts); }
    }

    private async Task ReadMicMeterStreamAsync(Stream stdout, CancellationToken ct)
    {
        byte[] buf = new byte[4096];
        int carry = 0;
        try
        {
            while (!ct.IsCancellationRequested && !IsDisposed)
            {
                int read = await stdout.ReadAsync(buf.AsMemory(carry, buf.Length - carry), ct).ConfigureAwait(false);
                if (read <= 0) break;
                int total = carry + read, aligned = total - (total % sizeof(float));
                if (aligned > 0) { Volatile.Write(ref _micPeakBits, BitConverter.SingleToInt32Bits(ComputeFloat32Peak(buf.AsSpan(0, aligned)))); Volatile.Write(ref _lastMicFrameTicks, Environment.TickCount64); }
                carry = total - aligned;
                if (carry > 0) Buffer.BlockCopy(buf, aligned, buf, 0, carry);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private void EnsureMonitorStarted()
    {
        if (!_enableMonitoring || IsDisposed) return;
        lock (_monitorGate)
        {
            if (_monitorStartAttempted || _monitorProcess is not null || IsDisposed) return;
            _monitorStartAttempted = true;
            try
            {
                IManagedLinuxProcess proc = _processRunner.StartManaged(_processRunner.FindExecutable(PwDumpExecutable) ?? PwDumpExecutable, ["--monitor"], redirectStandardOutput: true, redirectStandardError: false);
                if (proc.StandardOutputReader is not { } reader) { StopManaged(proc, null); return; }
                var cts = new CancellationTokenSource();
                _monitorProcess = proc; _monitorCts = cts;
                _ = Task.Run(() => RunMonitorLoopAsync(reader, cts.Token), cts.Token);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { }
        }
    }

    private async Task RunMonitorLoopAsync(StreamReader reader, CancellationToken ct)
    {
        var filter = new PipeWireMonitorFrameFilter(id => _knownRelevantObjectIds.ContainsKey(id));
        var frame = new StringBuilder();
        CancellationTokenSource? debounceCts = null;
        int depth = 0; bool inStr = false, esc = false, hasContent = false, tooLarge = false;
        try
        {
            while (!ct.IsCancellationRequested && !IsDisposed && await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (depth == 0 && string.IsNullOrWhiteSpace(line)) continue;
                foreach (char c in line)
                {
                    if (depth > 0 && !tooLarge) { if (frame.Length < MaxMonitorFrameChars) frame.Append(c); else tooLarge = true; }
                    if (inStr) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') inStr = false; continue; }
                    if (c == '"') inStr = true;
                    else if (c == '[') { if (depth++ == 0) { frame.Clear().Append(c); hasContent = tooLarge = false; } }
                    else if (c == ']' && depth > 0 && --depth == 0)
                    {
                        bool refresh = hasContent && (tooLarge || filter.ShouldRefresh(frame.ToString()));
                        frame.Clear(); hasContent = tooLarge = false;
                        if (refresh)
                        {
                            try { debounceCts?.Cancel(); } catch (ObjectDisposedException) { }
                            debounceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            _ = DebouncedMonitorRefreshAsync(debounceCts);
                        }
                    }
                    else if (depth > 0 && !char.IsWhiteSpace(c)) hasContent = true;
                }
                if (depth > 0 && !tooLarge) { if (frame.Length < MaxMonitorFrameChars) frame.Append('\n'); else tooLarge = true; }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        finally { try { debounceCts?.Cancel(); } catch (ObjectDisposedException) { } }
    }

    private async Task DebouncedMonitorRefreshAsync(CancellationTokenSource cts)
    {
        try
        {
            if (_monitorDebounceDelay > TimeSpan.Zero) await Task.Delay(_monitorDebounceDelay, cts.Token).ConfigureAwait(false);
            if (!cts.IsCancellationRequested && !IsDisposed) await CheckForTopologyAndVolumeChangesAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or AudioBackendException or ObjectDisposedException or IOException) { }
        finally { cts.Dispose(); }
    }

    private async Task CheckForTopologyAndVolumeChangesAsync(CancellationToken ct)
    {
        lock (_monitorRefreshGate) { if (_monitorRefreshRunning) { _monitorRefreshDirty = true; return; } _monitorRefreshRunning = true; _monitorRefreshDirty = false; }
        while (true)
        {
            bool again = false;
            try
            {
                PipeWireGraphSnapshot snap = await QueryGraphAsync(ct).ConfigureAwait(false);
                string sig = BuildHardwareTopologySignature(snap);
                bool changed; string? pb, cap;
                lock (_stateGate) { changed = !string.Equals(_lastHardwareTopologySignature, sig, StringComparison.Ordinal); _lastHardwareTopologySignature = sig; pb = _resolvedPlaybackNodeName; cap = _resolvedCaptureNodeName; }
                if (changed && !IsDisposed) EndpointsChanged?.Invoke(this, EventArgs.Empty);
                await CheckNodeVolumeChangeAsync(snap, pb, false, ct).ConfigureAwait(false);
                await CheckNodeVolumeChangeAsync(snap, cap, true, ct).ConfigureAwait(false);
            }
            finally { lock (_monitorRefreshGate) { if (_monitorRefreshDirty && !ct.IsCancellationRequested && !IsDisposed) { _monitorRefreshDirty = false; again = true; } else _monitorRefreshRunning = false; } }
            if (!again) break;
        }
    }

    private async Task CheckNodeVolumeChangeAsync(PipeWireGraphSnapshot snap, string? name, bool isCapture, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || !_nodeIdsByName.ContainsKey(name) || IsMuteWriteInFlight(name)) return;
        PipeWireNodeInfo? info = snap.Nodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
        (float vol, bool muted) = info is { VolumeScalar: { } v, IsMuted: { } m } ? (v, m) : await QueryWpctlVolumeAsync(name, ct).ConfigureAwait(false);
        bool changed;
        lock (_stateGate)
        {
            (float Volume, bool Muted)? prev = isCapture ? _lastCaptureState : _lastPlaybackState;
            changed = prev is null || MathF.Abs(prev.Value.Volume - vol) > VolumeChangeEpsilon || prev.Value.Muted != muted;
            if (isCapture) _lastCaptureState = (vol, muted); else _lastPlaybackState = (vol, muted);
        }
        if (changed && !IsDisposed) EndpointVolumeChanged?.Invoke(this, new(name, isCapture, vol, muted));
    }

    private void UpdateTrackedState(string id, float? volume, bool? muted)
    {
        lock (_stateGate)
        {
            if (_resolvedPlaybackNodeName is not null && string.Equals(_resolvedPlaybackNodeName, id, StringComparison.OrdinalIgnoreCase))
                _lastPlaybackState = (volume ?? _lastPlaybackState?.Volume ?? 1.0f, muted ?? _lastPlaybackState?.Muted ?? false);
            if (_resolvedCaptureNodeName is not null && string.Equals(_resolvedCaptureNodeName, id, StringComparison.OrdinalIgnoreCase))
                _lastCaptureState = (volume ?? _lastCaptureState?.Volume ?? 1.0f, muted ?? _lastCaptureState?.Muted ?? false);
        }
    }

    private void StopManagedField(Lock gate, ref IManagedLinuxProcess? processField, ref CancellationTokenSource? ctsField, bool clearMeteredNode)
    {
        IManagedLinuxProcess? p; CancellationTokenSource? c;
        lock (gate) { p = processField; c = ctsField; processField = null; ctsField = null; if (clearMeteredNode) _meteredCaptureNodeName = null; }
        StopManaged(p, c);
    }

    private static void StopManaged(IManagedLinuxProcess? p, CancellationTokenSource? c)
    {
        try { c?.Cancel(); } catch { }
        try { p?.Terminate(TimeSpan.Zero); p?.Dispose(); } catch { }
        c?.Dispose();
    }

    private static string BuildHardwareTopologySignature(PipeWireGraphSnapshot s) =>
        string.Join('|', s.Nodes.Where(static n => !n.IsUngenuityVirtualNode && (n.IsAudioSink || n.IsAudioSource))
            .OrderBy(static n => n.MediaClass, StringComparer.OrdinalIgnoreCase).ThenBy(static n => n.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static n => $"{n.MediaClass}:{n.Name}:{n.Id}:{n.VendorId}:{n.ProductId}"));

    private sealed class MuteWriteCoalescer
    {
        private int _inFlight;
        public Lock Gate { get; } = new();
        public bool DesiredMute { get; set; }
        public bool HasPending { get; set; }
        public Task? FlushTask { get; set; }
        public bool IsInFlight { get => Volatile.Read(ref _inFlight) != 0; set => Volatile.Write(ref _inFlight, value ? 1 : 0); }
    }
}
