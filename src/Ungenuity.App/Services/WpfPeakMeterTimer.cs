using System.Windows.Threading;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Services;

public sealed class WpfPeakMeterTimer : IPeakMeterTimer
{
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public WpfPeakMeterTimer()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(50),
        };
        _timer.Tick += OnTimerTick;
    }

    public event EventHandler? Tick;

    public bool IsRunning => _timer.IsEnabled;

    public void Start()
    {
        if (!_disposed && !_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    public void Stop()
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
    }

    private void OnTimerTick(object? sender, EventArgs e) =>
        Tick?.Invoke(this, EventArgs.Empty);
}
