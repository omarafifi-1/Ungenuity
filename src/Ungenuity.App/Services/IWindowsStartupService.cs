namespace Ungenuity.App.Services;

public interface IWindowsStartupService
{
    bool IsEnabled();

    void SetEnabled(bool enabled);
}
