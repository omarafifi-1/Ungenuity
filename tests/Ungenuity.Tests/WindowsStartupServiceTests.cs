using Microsoft.Win32;
using Ungenuity.App.Services;

namespace Ungenuity.Tests;

public sealed class WindowsStartupServiceTests : IDisposable
{
    private readonly string _testSubKey = $@"Software\UngenuityTests\Startup_{Guid.NewGuid():N}";

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_testSubKey, throwOnMissingSubKey: false);
    }

    [Fact]
    public void SetEnabledTrue_WritesUngenuityValueAndRemovesLegacyCloudControlValue()
    {
        using (RegistryKey legacyKey = Registry.CurrentUser.CreateSubKey(_testSubKey, writable: true))
        {
            legacyKey.SetValue(WindowsStartupService.LegacyValueName, "\"C:\\Old\\CloudControl.App.exe\"", RegistryValueKind.String);
        }

        var service = new WindowsStartupService(@"C:\Apps\Ungenuity.App.exe", _testSubKey);
        service.SetEnabled(true);

        Assert.True(service.IsEnabled());

        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_testSubKey, writable: false);
        Assert.NotNull(key);
        Assert.Equal("\"C:\\Apps\\Ungenuity.App.exe\"", key.GetValue(WindowsStartupService.ValueName));
        Assert.Null(key.GetValue(WindowsStartupService.LegacyValueName));
    }

    [Fact]
    public void SetEnabledFalse_DeletesUngenuityAndLegacyValues()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_testSubKey, writable: true))
        {
            key.SetValue(WindowsStartupService.ValueName, "\"C:\\Apps\\Ungenuity.App.exe\"", RegistryValueKind.String);
            key.SetValue(WindowsStartupService.LegacyValueName, "\"C:\\Old\\CloudControl.App.exe\"", RegistryValueKind.String);
        }

        var service = new WindowsStartupService(@"C:\Apps\Ungenuity.App.exe", _testSubKey);
        service.SetEnabled(false);

        Assert.False(service.IsEnabled());

        using RegistryKey? reopened = Registry.CurrentUser.OpenSubKey(_testSubKey, writable: false);
        Assert.NotNull(reopened);
        Assert.Null(reopened.GetValue(WindowsStartupService.ValueName));
        Assert.Null(reopened.GetValue(WindowsStartupService.LegacyValueName));
    }

    [Fact]
    public void IsEnabled_WhenOnlyLegacyCloudControlValueExists_ReturnsFalseAndCleansUpLegacyValue()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_testSubKey, writable: true))
        {
            key.SetValue(WindowsStartupService.LegacyValueName, "\"C:\\Old\\CloudControl.App.exe\"", RegistryValueKind.String);
        }

        var service = new WindowsStartupService(@"C:\Apps\Ungenuity.App.exe", _testSubKey);

        Assert.False(service.IsEnabled());

        using RegistryKey? reopened = Registry.CurrentUser.OpenSubKey(_testSubKey, writable: false);
        Assert.NotNull(reopened);
        Assert.Null(reopened.GetValue(WindowsStartupService.LegacyValueName));
    }
}
