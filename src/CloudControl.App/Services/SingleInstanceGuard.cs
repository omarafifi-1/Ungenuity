namespace CloudControl.App.Services;

public sealed class SingleInstanceGuard : IDisposable
{
    public const string MutexName = @"Local\CloudControl.SingleInstance.Mutex";
    public const string ActivateEventName = @"Local\CloudControl.SingleInstance.ActivateEvent";
    public const string AckEventName = @"Local\CloudControl.SingleInstance.AckEvent";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private readonly EventWaitHandle _ackEvent;
    private readonly ManualResetEventSlim _shutdownEvent = new(initialState: false);
    private readonly bool _ownsMutex;

    private Thread? _listenerThread;
    private bool _disposed;

    public SingleInstanceGuard(
        string mutexName = MutexName,
        string activateEventName = ActivateEventName,
        string ackEventName = AckEventName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);
        ArgumentException.ThrowIfNullOrWhiteSpace(activateEventName);
        ArgumentException.ThrowIfNullOrWhiteSpace(ackEventName);

        _mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        bool acquired = createdNew;
        if (!createdNew)
        {
            try
            {
                acquired = _mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                // Previous primary instance exited without releasing the mutex; claim ownership.
                acquired = true;
            }
        }

        _ownsMutex = acquired;
        IsPrimaryInstance = acquired;

        _activateEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            activateEventName);

        _ackEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            ackEventName);
    }

    public bool IsPrimaryInstance { get; }

    public bool TrySignalPrimaryAndWaitForAck(TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _ackEvent.Reset();
        _activateEvent.Set();
        return _ackEvent.WaitOne(timeout);
    }

    public void StartListening(Func<bool> onActivateAndConfirmVisible)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(onActivateAndConfirmVisible);

        if (!IsPrimaryInstance || _listenerThread is not null)
        {
            return;
        }

        _listenerThread = new Thread(() =>
        {
            WaitHandle[] handles = [_activateEvent, _shutdownEvent.WaitHandle];
            while (!_disposed)
            {
                int signaledIndex;
                try
                {
                    signaledIndex = WaitHandle.WaitAny(handles);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (signaledIndex != 0 || _disposed)
                {
                    break;
                }

                bool confirmed;
                try
                {
                    confirmed = onActivateAndConfirmVisible();
                }
                catch
                {
                    confirmed = false;
                }

                if (confirmed && !_disposed)
                {
                    try
                    {
                        _ackEvent.Set();
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }
            }
        })
        {
            IsBackground = true,
            Name = "CloudControl.SingleInstanceListener",
        };

        _listenerThread.Start();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdownEvent.Set();

        if (_listenerThread is not null && _listenerThread.IsAlive)
        {
            _listenerThread.Join(TimeSpan.FromSeconds(1));
        }

        if (_ownsMutex)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Ignore if mutex was abandoned or already released on another thread.
            }
        }

        _ackEvent.Dispose();
        _activateEvent.Dispose();
        _shutdownEvent.Dispose();
        _mutex.Dispose();
    }
}
