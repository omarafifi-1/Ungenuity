using Ungenuity.Core.Interfaces;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Avalonia.Services.Fallback;

/// <summary>
/// Wraps <see cref="IHeadsetDriverDiscovery"/> so HID enumeration errors on restricted/headless hosts
/// fall back to <c>null</c> instead of crashing startup or device refresh.
/// </summary>
public sealed class SafeHeadsetDriverDiscovery : IHeadsetDriverDiscovery
{
    private readonly IHeadsetDriverDiscovery? _inner;

    public SafeHeadsetDriverDiscovery(IHeadsetDriverDiscovery? inner)
    {
        _inner = inner;
    }

    public IHeadsetDriver? DiscoverPreferredDriver()
    {
        if (_inner is null)
        {
            return null;
        }

        try
        {
            return _inner.DiscoverPreferredDriver();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or DllNotFoundException or TypeInitializationException)
        {
            StartupLogger.LogException("SafeHeadsetDriverDiscovery", ex);
            return null;
        }
    }
}
