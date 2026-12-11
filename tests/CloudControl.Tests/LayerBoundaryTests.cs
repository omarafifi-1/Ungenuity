using System.Reflection;
using CloudControl.Core.Capabilities;

namespace CloudControl.Tests;

public sealed class LayerBoundaryTests
{
    private static readonly string[] ForbiddenWpfAssemblies =
    [
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase",
        "System.Xaml",
    ];

    [Fact]
    public void CoreAssembly_HasNoExternalHidAudioOrUiDependencies()
    {
        var referencedNames = typeof(HeadsetCapabilities).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(referencedNames, n => n.Contains("HidSharp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("NAudio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n =>
            ForbiddenWpfAssemblies.Contains(n, StringComparer.OrdinalIgnoreCase) ||
            n.StartsWith("System.Windows", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HardwareHidAssembly_HasNoAudioOrUiDependencies()
    {
        var hidAssembly = Assembly.Load("CloudControl.Hardware.Hid");
        var referencedNames = hidAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(referencedNames, n => n.Contains("NAudio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n =>
            ForbiddenWpfAssemblies.Contains(n, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void AudioWindowsAssembly_HasNoHidOrUiDependencies()
    {
        var audioAssembly = Assembly.Load("CloudControl.Audio.Windows");
        var referencedNames = audioAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(referencedNames, n => n.Contains("HidSharp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n =>
            ForbiddenWpfAssemblies.Contains(n, StringComparer.OrdinalIgnoreCase));
    }
}
