using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using CloudControl.Audio.Windows.Endpoints;
using CloudControl.Core.Models;

namespace CloudControl.Tests;

public sealed class WindowsAudioEndpointServiceTests
{
    [Fact]
    public async Task MtaComDispatcher_ExecutesWorkInMtaEvenWhenInvokedFromStaThread()
    {
        using var dispatcher = new MtaComDispatcher();
        ApartmentState? asyncWorkerApartment = null;
        ApartmentState? syncWorkerApartment = null;
        Exception? threadFailure = null;

        var staThread = new Thread(() =>
        {
            try
            {
                Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());

                asyncWorkerApartment = dispatcher
                    .InvokeAsync(() => Thread.CurrentThread.GetApartmentState())
                    .GetAwaiter()
                    .GetResult();

                bool ran = dispatcher.TryInvokeSynchronous(
                    () => Thread.CurrentThread.GetApartmentState(),
                    TimeSpan.FromSeconds(2),
                    out ApartmentState syncResult);

                Assert.True(ran);
                syncWorkerApartment = syncResult;
            }
            catch (Exception ex)
            {
                threadFailure = ex;
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join(TimeSpan.FromSeconds(5));

        if (threadFailure is not null)
        {
            ExceptionDispatchInfo.Capture(threadFailure).Throw();
        }

        Assert.Equal(ApartmentState.MTA, asyncWorkerApartment);
        Assert.Equal(ApartmentState.MTA, syncWorkerApartment);

        await Task.CompletedTask;
    }

    [Fact]
    public async Task WindowsAudioEndpointService_InitializedOnMta_CanBeQueriedFromStaThreadWithoutApartmentMismatch()
    {
        using var service = new WindowsAudioEndpointService();

        // Simulate startup InitializeAsync() initializing COM on a ThreadPool MTA thread.
        (IReadOnlyList<AudioEndpointInfo> playback, IReadOnlyList<AudioEndpointInfo> capture) = await Task.Run(async () =>
        {
            IReadOnlyList<AudioEndpointInfo> pb = await service.GetPlaybackEndpointsAsync();
            IReadOnlyList<AudioEndpointInfo> cap = await service.GetCaptureEndpointsAsync();
            _ = await service.FindHeadsetPlaybackEndpointAsync();
            _ = await service.FindHeadsetCaptureEndpointAsync();
            return (pb, cap);
        });

        Exception? staException = null;
        float micPeak = -1.0f;
        float endpointPeak = -1.0f;

        var staThread = new Thread(() =>
        {
            try
            {
                Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());

                micPeak = service.GetHeadsetMicPeakLevel();
                IReadOnlyList<AudioEndpointInfo> staPlayback = service.GetPlaybackEndpointsAsync().GetAwaiter().GetResult();
                IReadOnlyList<AudioEndpointInfo> staCapture = service.GetCaptureEndpointsAsync().GetAwaiter().GetResult();

                Assert.Equal(playback.Count, staPlayback.Count);
                Assert.Equal(capture.Count, staCapture.Count);

                AudioEndpointInfo? sampleEndpoint = staCapture.FirstOrDefault() ?? staPlayback.FirstOrDefault();
                if (sampleEndpoint is not null)
                {
                    endpointPeak = service.GetPeakLevel(sampleEndpoint.Id);

                    try
                    {
                        _ = service.GetMasterVolumeAsync(sampleEndpoint.Id).GetAwaiter().GetResult();
                        _ = service.GetMuteAsync(sampleEndpoint.Id).GetAwaiter().GetResult();
                    }
                    catch (COMException)
                    {
                        // Acceptable if a specific virtual device does not expose endpoint volume controls,
                        // whereas InvalidCastException (E_NOINTERFACE from STA/MTA mismatch) must never occur.
                    }
                }
                else
                {
                    endpointPeak = 0.0f;
                }
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join(TimeSpan.FromSeconds(10));

        if (staException is not null)
        {
            ExceptionDispatchInfo.Capture(staException).Throw();
        }

        Assert.InRange(micPeak, 0.0f, 1.0f);
        Assert.InRange(endpointPeak, 0.0f, 1.0f);
    }
}
