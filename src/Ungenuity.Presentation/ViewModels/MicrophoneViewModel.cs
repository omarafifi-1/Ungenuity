using System.Globalization;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class MicrophoneViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromMilliseconds(120);

    private readonly IAudioEndpointService _audioEndpointService;
    private readonly IProfileApplierService _profileApplier;
    private readonly IUiDispatcher _dispatcher;
    private readonly IPeakMeterTimer _peakMeterTimer;
    private readonly TimeSpan _dspDebounceDelay;
    private readonly Lock _debounceGate = new();

    private CancellationTokenSource? _dspDebounceCts;
    private string? _captureEndpointId;
    private bool _suppressEndpointWrites;
    private bool _suppressDspWrites;
    private int _peakPollInFlight;
    private bool _disposed;

    public MicrophoneViewModel(
        IAudioEndpointService audioEndpointService,
        IProfileApplierService profileApplier,
        IUiDispatcher dispatcher,
        IPeakMeterTimer peakMeterTimer,
        TimeSpan? dspDebounceDelay = null)
    {
        _audioEndpointService = audioEndpointService ?? throw new ArgumentNullException(nameof(audioEndpointService));
        _profileApplier = profileApplier ?? throw new ArgumentNullException(nameof(profileApplier));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _peakMeterTimer = peakMeterTimer ?? throw new ArgumentNullException(nameof(peakMeterTimer));
        _dspDebounceDelay = dspDebounceDelay ?? DefaultDebounceDelay;

        _peakMeterTimer.Tick += OnPeakMeterTimerTick;

        CaptureEndpointName = "Headset microphone endpoint not detected";
        HighPassHz = MicDspSettings.DefaultHighPassHz;
    }

    public Action<string, string, bool>? StatusReporter { get; set; }

    [ObservableProperty]
    public partial double MicVolumePercent { get; set; }

    [ObservableProperty]
    public partial bool IsMicMuted { get; set; }

    [ObservableProperty]
    public partial bool IsHardwareMicMuted { get; set; }

    [ObservableProperty]
    public partial double MicPeakLevel { get; set; }

    [ObservableProperty]
    public partial string CaptureEndpointName { get; set; }

    [ObservableProperty]
    public partial bool HasCaptureEndpoint { get; set; }

    [ObservableProperty]
    public partial bool RnNoiseEnabled { get; set; }

    [ObservableProperty]
    public partial string? RnnoiseChunkData { get; set; }

    [ObservableProperty]
    public partial bool HighPassEnabled { get; set; }

    [ObservableProperty]
    public partial double HighPassHz { get; set; }

    [ObservableProperty]
    public partial double LowGainDb { get; set; }

    [ObservableProperty]
    public partial double MidGainDb { get; set; }

    [ObservableProperty]
    public partial double HighGainDb { get; set; }

    [ObservableProperty]
    public partial double GainDb { get; set; }

    public string HighPassHzDisplay =>
        string.Create(CultureInfo.InvariantCulture, $"{HighPassHz:0} Hz");

    public string LowGainDisplay => FormatDb(LowGainDb);
    public string MidGainDisplay => FormatDb(MidGainDb);
    public string HighGainDisplay => FormatDb(HighGainDb);
    public string GainDbDisplay => FormatDb(GainDb);

    public async Task<AudioEndpointInfo?> RefreshCaptureEndpointAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return null;
        }

        AudioEndpointInfo? endpoint = await _audioEndpointService
            .FindHeadsetCaptureEndpointAsync(cancellationToken)
            .ConfigureAwait(false);

        if (endpoint is null)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                _suppressEndpointWrites = true;
                try
                {
                    _captureEndpointId = null;
                    HasCaptureEndpoint = false;
                    CaptureEndpointName = "Headset microphone endpoint not detected";
                    MicPeakLevel = 0.0;
                }
                finally
                {
                    _suppressEndpointWrites = false;
                }
            }).ConfigureAwait(false);
            return null;
        }

        float volumeScalar = await _audioEndpointService
            .GetMasterVolumeAsync(endpoint.Id, cancellationToken)
            .ConfigureAwait(false);
        bool muted = await _audioEndpointService
            .GetMuteAsync(endpoint.Id, cancellationToken)
            .ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressEndpointWrites = true;
            try
            {
                _captureEndpointId = endpoint.Id;
                HasCaptureEndpoint = true;
                CaptureEndpointName = endpoint.FriendlyName;
                MicVolumePercent = Math.Round(Math.Clamp(volumeScalar, 0.0f, 1.0f) * 100.0, 1);
                IsMicMuted = muted;
            }
            finally
            {
                _suppressEndpointWrites = false;
            }
        }).ConfigureAwait(false);

        return endpoint;
    }

    public void HandleVolumeChanged(AudioVolumeChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (_disposed || !e.IsCapture || string.IsNullOrWhiteSpace(_captureEndpointId))
        {
            return;
        }

        if (!string.Equals(e.EndpointId, _captureEndpointId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            _suppressEndpointWrites = true;
            try
            {
                MicVolumePercent = Math.Round(Math.Clamp(e.MasterVolumeScalar, 0.0f, 1.0f) * 100.0, 1);
                IsMicMuted = e.Muted;
            }
            finally
            {
                _suppressEndpointWrites = false;
            }
        });
    }

    public void SetMeterActive(bool isWindowVisible)
    {
        if (_disposed)
        {
            return;
        }

        if (isWindowVisible)
        {
            _peakMeterTimer.Start();
        }
        else
        {
            _peakMeterTimer.Stop();
            MicPeakLevel = 0.0;
        }
    }

    public void LoadFromProfile(MicDspSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        CancelPendingDebounce();

        _suppressDspWrites = true;
        try
        {
            RnNoiseEnabled = settings.RnNoiseEnabled;
            RnnoiseChunkData = string.IsNullOrWhiteSpace(settings.RnnoiseChunkData) ? null : settings.RnnoiseChunkData.Trim();
            HighPassEnabled = settings.HighPassEnabled;
            HighPassHz = Math.Clamp(settings.HighPassHz, 60.0, 160.0);
            LowGainDb = Math.Clamp(settings.LowGainDb, -12.0, 12.0);
            MidGainDb = Math.Clamp(settings.MidGainDb, -12.0, 12.0);
            HighGainDb = Math.Clamp(settings.HighGainDb, -12.0, 12.0);
            GainDb = Math.Clamp(settings.GainDb, -12.0, 12.0);
        }
        finally
        {
            _suppressDspWrites = false;
        }
    }

    public MicDspSettings ToMicDspSettings() =>
        new(
            RnNoiseEnabled: RnNoiseEnabled,
            RnnoiseChunkData: string.IsNullOrWhiteSpace(RnnoiseChunkData) ? null : RnnoiseChunkData.Trim(),
            HighPassEnabled: HighPassEnabled,
            HighPassHz: Math.Round(HighPassHz, 0),
            LowGainDb: Math.Round(LowGainDb, 2),
            MidGainDb: Math.Round(MidGainDb, 2),
            HighGainDb: Math.Round(HighGainDb, 2),
            GainDb: Math.Round(GainDb, 2));

    [RelayCommand]
    private void ToggleMicMute()
    {
        IsMicMuted = !IsMicMuted;
    }

    [RelayCommand]
    private async Task ResetMicDspAsync()
    {
        CancelPendingDebounce();
        LoadFromProfile(MicDspSettings.Default);
        await ApplyMicDspNowAsync().ConfigureAwait(false);
    }

    public Task FlushPendingMicDspAsync()
    {
        CancelPendingDebounce();
        return ApplyMicDspNowAsync();
    }

    partial void OnMicVolumePercentChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.0, 100.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            MicVolumePercent = clamped;
            return;
        }

        if (_suppressEndpointWrites || string.IsNullOrWhiteSpace(_captureEndpointId))
        {
            return;
        }

        string endpointId = _captureEndpointId;
        float scalar = (float)(clamped / 100.0);
        _ = SetMasterVolumeSafeAsync(endpointId, scalar);
    }

    partial void OnIsMicMutedChanged(bool value)
    {
        if (_suppressEndpointWrites || string.IsNullOrWhiteSpace(_captureEndpointId))
        {
            return;
        }

        string endpointId = _captureEndpointId;
        _ = SetMuteSafeAsync(endpointId, value);
    }

    partial void OnRnNoiseEnabledChanged(bool value)
    {
        if (!_suppressDspWrites)
        {
            CancelPendingDebounce();
            _ = ApplyMicDspNowAsync();
        }
    }

    partial void OnRnnoiseChunkDataChanged(string? value)
    {
        if (!_suppressDspWrites)
        {
            ScheduleDebouncedMicApply();
        }
    }

    partial void OnHighPassEnabledChanged(bool value)
    {
        if (!_suppressDspWrites)
        {
            CancelPendingDebounce();
            _ = ApplyMicDspNowAsync();
        }
    }

    partial void OnHighPassHzChanged(double value)
    {
        double clamped = Math.Clamp(value, 60.0, 160.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            HighPassHz = clamped;
            return;
        }

        OnPropertyChanged(nameof(HighPassHzDisplay));
        if (!_suppressDspWrites)
        {
            ScheduleDebouncedMicApply();
        }
    }

    partial void OnLowGainDbChanged(double value)
    {
        double clamped = Math.Clamp(value, -12.0, 12.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            LowGainDb = clamped;
            return;
        }

        OnPropertyChanged(nameof(LowGainDisplay));
        if (!_suppressDspWrites)
        {
            ScheduleDebouncedMicApply();
        }
    }

    partial void OnMidGainDbChanged(double value)
    {
        double clamped = Math.Clamp(value, -12.0, 12.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            MidGainDb = clamped;
            return;
        }

        OnPropertyChanged(nameof(MidGainDisplay));
        if (!_suppressDspWrites)
        {
            ScheduleDebouncedMicApply();
        }
    }

    partial void OnHighGainDbChanged(double value)
    {
        double clamped = Math.Clamp(value, -12.0, 12.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            HighGainDb = clamped;
            return;
        }

        OnPropertyChanged(nameof(HighGainDisplay));
        if (!_suppressDspWrites)
        {
            ScheduleDebouncedMicApply();
        }
    }

    partial void OnGainDbChanged(double value)
    {
        double clamped = Math.Clamp(value, -12.0, 12.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            GainDb = clamped;
            return;
        }

        OnPropertyChanged(nameof(GainDbDisplay));
        if (!_suppressDspWrites)
        {
            ScheduleDebouncedMicApply();
        }
    }

    private void OnPeakMeterTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (!HasCaptureEndpoint)
        {
            MicPeakLevel = 0.0;
            return;
        }

        if (Interlocked.CompareExchange(ref _peakPollInFlight, 1, 0) != 0)
        {
            return;
        }

        _ = PollPeakLevelOffUiThreadAsync();
    }

    private async Task PollPeakLevelOffUiThreadAsync()
    {
        try
        {
            float peak = await Task.Run(_audioEndpointService.GetHeadsetMicPeakLevel).ConfigureAwait(false);
            double percent = Math.Round(Math.Clamp(peak, 0.0f, 1.0f) * 100.0, 1);

            _dispatcher.Invoke(() =>
            {
                if (!_disposed && _peakMeterTimer.IsRunning && HasCaptureEndpoint)
                {
                    MicPeakLevel = percent;
                }
            });
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException or ObjectDisposedException)
        {
            _dispatcher.Invoke(() =>
            {
                if (!_disposed)
                {
                    MicPeakLevel = 0.0;
                }
            });
        }
        finally
        {
            Volatile.Write(ref _peakPollInFlight, 0);
        }
    }

    private void ScheduleDebouncedMicApply()
    {
        if (_disposed)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_debounceGate)
        {
            _dspDebounceCts?.Cancel();
            _dspDebounceCts?.Dispose();
            _dspDebounceCts = new CancellationTokenSource();
            cts = _dspDebounceCts;
        }

        _ = DebouncedApplyAsync(cts.Token);
    }

    private async Task DebouncedApplyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_dspDebounceDelay > TimeSpan.Zero)
            {
                await Task.Delay(_dspDebounceDelay, cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            await ApplyMicDspNowAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer slider movement.
        }
    }

    private async Task ApplyMicDspNowAsync(CancellationToken cancellationToken = default)
    {
        DspApplyResult result = await _profileApplier
            .ApplyMicDspAsync(ToMicDspSettings(), cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            ReportStatus(
                "Equalizer APO Write Failed",
                result.ErrorMessage ?? "Unable to write microphone DSP config.",
                isError: true);
        }
    }

    private async Task SetMasterVolumeSafeAsync(string endpointId, float scalar)
    {
        try
        {
            await _audioEndpointService.SetMasterVolumeAsync(endpointId, scalar).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or InvalidCastException or ObjectDisposedException)
        {
            ReportStatus("Microphone Volume Error", ex.Message, isError: true);
        }
    }

    private async Task SetMuteSafeAsync(string endpointId, bool muted)
    {
        try
        {
            await _audioEndpointService.SetMuteAsync(endpointId, muted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or InvalidCastException or ObjectDisposedException)
        {
            ReportStatus("Microphone Mute Error", ex.Message, isError: true);
        }
    }

    private void ReportStatus(string title, string message, bool isError) =>
        _dispatcher.Invoke(() => StatusReporter?.Invoke(title, message, isError));

    private void CancelPendingDebounce()
    {
        lock (_debounceGate)
        {
            _dspDebounceCts?.Cancel();
            _dspDebounceCts?.Dispose();
            _dspDebounceCts = null;
        }
    }

    private static string FormatDb(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{(value >= 0.0 ? "+" : string.Empty)}{value:0.0} dB");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingDebounce();
        _peakMeterTimer.Stop();
        _peakMeterTimer.Tick -= OnPeakMeterTimerTick;
    }
}
