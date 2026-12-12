using System.Diagnostics.CodeAnalysis;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Tests;

public sealed class HidInterruptSessionTests
{
    [Fact]
    public async Task SendAndQuery_ZeroPadShortFramesAndRejectOversizedFrames()
    {
        var stream = new FakeInterruptStream(maxIn: 64, maxOut: 64);
        await using var session = new HidInterruptSession(stream);

        await Assert.ThrowsAsync<ArgumentException>(() => session.SendAsync([]));
        await Assert.ThrowsAsync<ArgumentException>(() => session.SendAsync(new byte[65]));

        await session.SendAsync([0x21, 0xBB, 0x03]);
        byte[] sent = Assert.Single(stream.SentReports);
        Assert.Equal(64, sent.Length);
        Assert.Equal(0x21, sent[0]);
        Assert.Equal(0xBB, sent[1]);
        Assert.Equal(0x03, sent[2]);
        Assert.All(sent[3..], b => Assert.Equal(0, b));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            session.QueryAsync(new byte[65], _ => true, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task QueryAsync_DoesNotCollideWithAsyncEventsAndCopiesEachPacket()
    {
        var stream = new FakeInterruptStream(maxIn: 64, maxOut: 64);
        await using var session = new HidInterruptSession(stream);

        var asyncEvents = new List<byte[]>();
        var eventsReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.InputReportReceived += (_, data) =>
        {
            asyncEvents.Add(data.ToArray());
            if (asyncEvents.Count >= 2)
            {
                eventsReceived.TrySetResult(true);
            }
        };

        // Enqueue an unsolicited async event BEFORE the matching query response arrives,
        // plus another unsolicited event right after, reusing the same underlying byte values in stream.
        stream.OnWriteAction = _ =>
        {
            stream.EnqueueInputReport(new byte[] { 0x21, 0x05, 0xAA }); // unsolicited event
            stream.EnqueueInputReport(new byte[] { 0x21, 0x11, 0x55 }); // query response
            stream.EnqueueInputReport(new byte[] { 0x21, 0x06, 0xBB }); // unsolicited event
        };

        byte[] reply = await session.QueryAsync(
            [0x21, 0x11, 0x00],
            packet => packet.Length >= 2 && packet.Span[0] == 0x21 && packet.Span[1] == 0x11,
            TimeSpan.FromSeconds(2));

        await eventsReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(0x11, reply[1]);
        Assert.Equal(0x55, reply[2]);

        Assert.Equal(2, asyncEvents.Count);
        Assert.Equal(0x05, asyncEvents[0][1]);
        Assert.Equal(0xAA, asyncEvents[0][2]);
        Assert.Equal(0x06, asyncEvents[1][1]);
        Assert.Equal(0xBB, asyncEvents[1][2]);
    }

    [Fact]
    public async Task ReaderLoop_IsolatesSubscriberExceptionsAndSerializesQueries()
    {
        var stream = new FakeInterruptStream(maxIn: 16, maxOut: 16);
        await using var session = new HidInterruptSession(stream);

        var secondEventTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        int callCount = 0;
        session.InputReportReceived += (_, data) =>
        {
            if (Interlocked.Increment(ref callCount) == 1)
            {
                throw new InvalidOperationException("Subscriber failure must not kill reader loop.");
            }

            secondEventTcs.TrySetResult(data.ToArray());
        };

        stream.EnqueueInputReport([0x01, 0xAA]);
        stream.EnqueueInputReport([0x02, 0xBB]);

        byte[] second = await secondEventTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0x02, second[0]);
        Assert.Equal(0xBB, second[1]);

        int active = 0;
        int maxConcurrent = 0;
        stream.OnWriteAction = frame =>
        {
            int current = Interlocked.Increment(ref active);
            maxConcurrent = Math.Max(maxConcurrent, current);
            Thread.Sleep(20);
            stream.EnqueueInputReport([(byte)frame[0], (byte)frame[1]]);
            Interlocked.Decrement(ref active);
        };

        Task<byte[]> q1 = session.QueryAsync([0x21, 0x01], p => p.Span[1] == 0x01, TimeSpan.FromSeconds(2));
        Task<byte[]> q2 = session.QueryAsync([0x21, 0x02], p => p.Span[1] == 0x02, TimeSpan.FromSeconds(2));

        byte[][] results = await Task.WhenAll(q1, q2);
        Assert.Equal(1, maxConcurrent);
        Assert.Equal(0x01, results[0][1]);
        Assert.Equal(0x02, results[1][1]);
    }

    [Fact]
    public async Task QueryAsync_TimesOutWhenNoMatchingResponseArrives()
    {
        var stream = new FakeInterruptStream(maxIn: 16, maxOut: 16);
        await using var session = new HidInterruptSession(stream);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            session.QueryAsync([0x21, 0x01], _ => false, TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task UnexpectedStreamFault_NotifiesFaultAndFailsInFlightQuery()
    {
        var stream = new FakeInterruptStream(maxIn: 16, maxOut: 16);
        await using var session = new HidInterruptSession(stream);

        var faultTcs = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.StreamFaulted += (_, ex) => faultTcs.TrySetResult(ex);

        stream.OnWriteAction = _ => stream.TriggerReadFault(new IOException("Dongle unplugged"));

        await Assert.ThrowsAsync<IOException>(() =>
            session.QueryAsync([0x21, 0x01], _ => true, TimeSpan.FromSeconds(2)));

        Exception fault = await faultTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsType<IOException>(fault);
    }

    [Fact]
    public async Task DisposeAsync_WhenReadThrowsDuringTeardown_DoesNotInvokeStreamFaulted()
    {
        var stream = new FakeInterruptStream(maxIn: 16, maxOut: 16)
        {
            ThrowIoExceptionOnDisposeUnblock = true,
        };
        var session = new HidInterruptSession(stream);

        bool faulted = false;
        session.StreamFaulted += (_, _) => faulted = true;

        // Give the reader loop a moment to block inside Read().
        await Task.Delay(30);
        await session.DisposeAsync();

        Assert.False(faulted);
        Assert.True(stream.IsDisposed);
    }

    private sealed class FakeInterruptStream(int maxIn, int maxOut) : IHidInterruptStream
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Func<byte[], int>> _readQueue = new();
        private bool _disposed;

        public string DevicePath => @"\\?\hid#vid_03f0&pid_fake&col01#fake";
        public int MaxInputReportLength => maxIn;
        public int MaxOutputReportLength => maxOut;
        public bool IsDisposed => _disposed;
        public bool ThrowIoExceptionOnDisposeUnblock { get; set; }
        public Action<byte[]>? OnWriteAction { get; set; }
        public List<byte[]> SentReports { get; } = [];

        public void EnqueueInputReport(byte[] payload)
        {
            _readQueue.Add(buffer =>
            {
                Array.Clear(buffer, 0, buffer.Length);
                int count = Math.Min(payload.Length, buffer.Length);
                Array.Copy(payload, 0, buffer, 0, count);
                return buffer.Length;
            });
        }

        public void TriggerReadFault(IOException ex)
        {
            _readQueue.Add(_ => throw ex);
        }

        public void Write(byte[] buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var copy = (byte[])buffer.Clone();
            SentReports.Add(copy);
            OnWriteAction?.Invoke(copy);
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            if (_disposed)
            {
                throw ThrowIoExceptionOnDisposeUnblock
                    ? new IOException("Stream closed during dispose.")
                    : new ObjectDisposedException(nameof(FakeInterruptStream));
            }

            try
            {
                if (_readQueue.TryTake(out var action, Timeout.Infinite))
                {
                    return action(buffer);
                }
            }
            catch (InvalidOperationException) when (_disposed)
            {
                throw ThrowIoExceptionOnDisposeUnblock
                    ? new IOException("Stream closed during dispose.")
                    : new ObjectDisposedException(nameof(FakeInterruptStream));
            }

            throw new TimeoutException();
        }

        public void Dispose()
        {
            _disposed = true;
            _readQueue.CompleteAdding();
        }
    }
}
