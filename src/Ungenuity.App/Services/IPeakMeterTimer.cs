namespace Ungenuity.App.Services;

public interface IPeakMeterTimer : IDisposable
{
    event EventHandler? Tick;

    bool IsRunning { get; }

    void Start();

    void Stop();
}
