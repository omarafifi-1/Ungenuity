using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace CloudControl.Audio.Windows.Endpoints;

/// <summary>
/// Executes all COM interactions on a single dedicated Multi-Threaded Apartment (MTA) worker
/// thread so callers from STA (such as the WPF UI thread) never cross COM apartment boundaries.
/// </summary>
public sealed class MtaComDispatcher : IDisposable
{
    private readonly Lock _lifecycleLock = new();
    private readonly BlockingCollection<Action> _queue = [];

    private Thread? _workerThread;
    private int _workerThreadId;
    private bool _workerStarted;
    private bool _disposed;

    public bool IsOnWorkerThread =>
        Volatile.Read(ref _workerThreadId) is int id &&
        id != 0 &&
        Thread.CurrentThread.ManagedThreadId == id;

    public Task<T> InvokeAsync<T>(Func<T> func, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(func);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        cancellationToken.ThrowIfCancellationRequested();

        if (IsOnWorkerThread)
        {
            try
            {
                return Task.FromResult(func());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;

        if (cancellationToken.CanBeCanceled)
        {
            registration = cancellationToken.Register(
                static state => ((TaskCompletionSource<T>)state!).TrySetCanceled(),
                tcs);
        }

        bool queued = TryEnqueue(() =>
        {
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                tcs.TrySetResult(func());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                registration.Dispose();
            }
        });

        if (!queued)
        {
            registration.Dispose();
            throw new ObjectDisposedException(nameof(MtaComDispatcher));
        }

        return tcs.Task;
    }

    public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return InvokeAsync(() =>
        {
            action();
            return true;
        }, cancellationToken);
    }

    public bool TryInvokeSynchronous<T>(Func<T> func, TimeSpan timeout, out T result)
    {
        ArgumentNullException.ThrowIfNull(func);

        if (Volatile.Read(ref _disposed))
        {
            result = default!;
            return false;
        }

        if (IsOnWorkerThread)
        {
            result = func();
            return true;
        }

        var gate = new object();
        bool completed = false;
        T? value = default;
        Exception? error = null;

        bool queued = TryEnqueue(() =>
        {
            try
            {
                value = func();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                lock (gate)
                {
                    completed = true;
                    Monitor.PulseAll(gate);
                }
            }
        });

        if (!queued)
        {
            result = default!;
            return false;
        }

        lock (gate)
        {
            if (!completed)
            {
                Monitor.Wait(gate, timeout);
            }

            if (!completed)
            {
                result = default!;
                return false;
            }
        }

        if (error is not null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }

        result = value!;
        return true;
    }

    public void EnqueueFireAndForget(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        TryEnqueue(action);
    }

    public void DisposeWithCleanup(Action cleanupOnMta)
    {
        ArgumentNullException.ThrowIfNull(cleanupOnMta);

        Thread? threadToJoin = null;
        bool runCleanupInline = false;

        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_workerStarted)
            {
                if (IsOnWorkerThread)
                {
                    runCleanupInline = true;
                }
                else
                {
                    try
                    {
                        _queue.Add(cleanupOnMta);
                    }
                    catch (InvalidOperationException)
                    {
                        // Queue was already completed.
                    }

                    threadToJoin = _workerThread;
                }
            }

            _queue.CompleteAdding();
        }

        if (runCleanupInline)
        {
            cleanupOnMta();
        }
        else if (threadToJoin is not null && threadToJoin.Join(TimeSpan.FromMilliseconds(1500)))
        {
            _queue.Dispose();
        }
        else if (!_workerStarted)
        {
            _queue.Dispose();
        }
    }

    public void Dispose() => DisposeWithCleanup(static () => { });

    private bool TryEnqueue(Action workItem)
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return false;
            }

            EnsureWorkerStartedLocked();

            try
            {
                _queue.Add(workItem);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    private void EnsureWorkerStartedLocked()
    {
        if (_workerStarted)
        {
            return;
        }

        var thread = new Thread(RunWorkerLoop)
        {
            IsBackground = true,
            Name = "CloudControl.AudioMtaWorker",
        };
        thread.SetApartmentState(ApartmentState.MTA);

        _workerThread = thread;
        _workerStarted = true;
        thread.Start();
    }

    private void RunWorkerLoop()
    {
        Volatile.Write(ref _workerThreadId, Environment.CurrentManagedThreadId);

        foreach (Action workItem in _queue.GetConsumingEnumerable())
        {
            try
            {
                workItem();
            }
            catch
            {
                // Individual callers capture exceptions via TCS or TryInvokeSynchronous.
            }
        }
    }
}
