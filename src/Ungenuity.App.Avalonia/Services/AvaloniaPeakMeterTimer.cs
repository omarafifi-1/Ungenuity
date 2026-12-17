using Avalonia.Threading;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Avalonia.Services;

public sealed class AvaloniaPeakMeterTimer : IPeakMeterTimer
{
    private DispatcherTimer? _timer;
    private bool _disposed;

    public event EventHandler? Tick;

    public bool IsRunning => _timer?.IsEnabled == true;

    public void Start()
    {
        if (_disposed || global::Avalonia.Application.Current is null)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            if (_disposed || global::Avalonia.Application.Current is null)
            {
                return;
            }

            if (_timer is null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(50),
                };
                _timer.Tick += OnTimerTick;
            }

            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        });
    }

    public void Stop()
    {
        if (_timer is null || global::Avalonia.Application.Current is null)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            if (_timer is not null && _timer.IsEnabled)
            {
                _timer.Stop();
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DispatcherTimer? timer = _timer;
        _timer = null;

        if (timer is null)
        {
            return;
        }

        if (global::Avalonia.Application.Current is null)
        {
            timer.Tick -= OnTimerTick;
            return;
        }

        RunOnUiThread(() =>
        {
            timer.Stop();
            timer.Tick -= OnTimerTick;
        });
    }

    private void OnTimerTick(object? sender, EventArgs e) =>
        Tick?.Invoke(this, EventArgs.Empty);

    private static void RunOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
