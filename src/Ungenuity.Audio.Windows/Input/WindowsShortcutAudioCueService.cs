using System.Buffers.Binary;
using System.Diagnostics;
using NAudio.Wave;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Audio.Windows.Input;

/// <summary>
/// Synthesizes and plays gentle in-memory PCM confirmation tones for global shortcut actions.
/// Zero external audio files are required; playback errors are logged and swallowed so shortcut
/// execution is never blocked or disrupted.
/// </summary>
public sealed class WindowsShortcutAudioCueService : IShortcutAudioCueService, IDisposable
{
    internal const int SampleRate = 48000;
    private const int ToneDurationMs = 36;
    private const int GapDurationMs = 8;
    private const int FadeDurationMs = 10;
    private const double PeakAmplitude = 0.12;
    private const int PlaybackTimeoutMs = 500;

    private static readonly WaveFormat PcmFormat = new(SampleRate, 16, 1);
    private static readonly byte[] ActivatedPcm = SynthesizeCuePcm(ShortcutCueKind.Activated);
    private static readonly byte[] DeactivatedPcm = SynthesizeCuePcm(ShortcutCueKind.Deactivated);

    private readonly SemaphoreSlim _playbackGate = new(1, 1);
    private readonly Lock _stateGate = new();

    private CancellationTokenSource? _activeCts;
    private WaveOutEvent? _activeOutput;
    private long _generation;
    private bool _disposed;

    public void PlayCue(ShortcutCueKind cue)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        byte[] pcm = cue == ShortcutCueKind.Activated ? ActivatedPcm : DeactivatedPcm;
        long requestGeneration;
        CancellationTokenSource requestCts;
        CancellationTokenSource? priorCts;
        WaveOutEvent? priorOutput;

        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            requestGeneration = ++_generation;
            priorCts = _activeCts;
            priorOutput = _activeOutput;
            requestCts = new CancellationTokenSource();
            _activeCts = requestCts;
        }

        TryCancelAndStop(priorCts, priorOutput);

        _ = Task.Run(() => PlayPcmSafeAsync(pcm, requestGeneration, requestCts));
    }

    internal static byte[] SynthesizeCuePcm(ShortcutCueKind cue)
    {
        (double firstHz, double secondHz) = cue == ShortcutCueKind.Activated
            ? (587.33, 880.0)   // D5 -> A5 (soft rising pair)
            : (659.25, 440.0);  // E5 -> A4 (soft falling pair)

        int toneSamples = (SampleRate * ToneDurationMs) / 1000;
        int gapSamples = (SampleRate * GapDurationMs) / 1000;
        int fadeSamples = (SampleRate * FadeDurationMs) / 1000;
        int totalSamples = toneSamples + gapSamples + toneSamples;

        byte[] buffer = new byte[totalSamples * sizeof(short)];

        WriteTone(buffer, sampleOffset: 0, toneSamples, fadeSamples, firstHz);
        WriteTone(buffer, sampleOffset: toneSamples + gapSamples, toneSamples, fadeSamples, secondHz);

        return buffer;
    }

    private static void WriteTone(
        byte[] buffer,
        int sampleOffset,
        int toneSamples,
        int fadeSamples,
        double frequencyHz)
    {
        int effectiveFade = Math.Min(fadeSamples, toneSamples / 2);
        double phaseIncrement = (2.0 * Math.PI * frequencyHz) / SampleRate;

        for (int i = 0; i < toneSamples; i++)
        {
            double envelope = 1.0;
            if (i < effectiveFade)
            {
                double t = i / (double)Math.Max(1, effectiveFade - 1);
                envelope = 0.5 * (1.0 - Math.Cos(Math.PI * t));
            }
            else if (i >= toneSamples - effectiveFade)
            {
                int distFromEnd = toneSamples - 1 - i;
                double t = distFromEnd / (double)Math.Max(1, effectiveFade - 1);
                envelope = 0.5 * (1.0 - Math.Cos(Math.PI * t));
            }

            double sample = Math.Sin(i * phaseIncrement) * PeakAmplitude * envelope;
            short pcm16 = (short)Math.Clamp(Math.Round(sample * short.MaxValue), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan((sampleOffset + i) * sizeof(short), sizeof(short)), pcm16);
        }
    }

    private async Task PlayPcmSafeAsync(byte[] pcm, long generation, CancellationTokenSource requestCts)
    {
        bool gateAcquired = false;
        MemoryStream? memoryStream = null;
        RawSourceWaveStream? waveStream = null;
        WaveOutEvent? output = null;

        try
        {
            await _playbackGate.WaitAsync(requestCts.Token).ConfigureAwait(false);
            gateAcquired = true;

            lock (_stateGate)
            {
                if (_disposed || _generation != generation || requestCts.IsCancellationRequested)
                {
                    return;
                }
            }

            memoryStream = new MemoryStream(pcm, writable: false);
            waveStream = new RawSourceWaveStream(memoryStream, PcmFormat);
            output = new WaveOutEvent();

            var stoppedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, _) => stoppedTcs.TrySetResult();

            lock (_stateGate)
            {
                if (_disposed || _generation != generation || requestCts.IsCancellationRequested)
                {
                    return;
                }

                _activeOutput = output;
            }

            output.Init(waveStream);
            output.Play();

            using var timeoutCts = new CancellationTokenSource(PlaybackTimeoutMs);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(requestCts.Token, timeoutCts.Token);
            using CancellationTokenRegistration cancelReg = linkedCts.Token.Register(() =>
            {
                try
                {
                    output.Stop();
                }
                catch
                {
                    // Device may already be torn down or disconnected.
                }

                stoppedTcs.TrySetResult();
            });

            await stoppedTcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer cue or disposed during shutdown.
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Ungenuity] Shortcut audio cue playback failed: {ex.Message}");
        }
        finally
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_activeOutput, output))
                {
                    _activeOutput = null;
                }

                if (ReferenceEquals(_activeCts, requestCts))
                {
                    _activeCts = null;
                }
            }

            if (output is not null)
            {
                try
                {
                    output.Dispose();
                }
                catch
                {
                    // Ignore disposal errors from disconnected audio drivers.
                }
            }

            waveStream?.Dispose();
            memoryStream?.Dispose();
            requestCts.Dispose();

            if (gateAcquired)
            {
                try
                {
                    _playbackGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Service is already disposed.
                }
            }
        }
    }

    private static void TryCancelAndStop(CancellationTokenSource? cts, WaveOutEvent? output)
    {
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already completed and disposed.
            }
        }

        if (output is not null)
        {
            try
            {
                output.Stop();
            }
            catch
            {
                // Ignore errors while interrupting an active output.
            }
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? ctsToCancel;
        WaveOutEvent? outputToStop;

        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ctsToCancel = _activeCts;
            outputToStop = _activeOutput;
            _activeCts = null;
            _activeOutput = null;
        }

        TryCancelAndStop(ctsToCancel, outputToStop);
        _playbackGate.Dispose();
    }
}
