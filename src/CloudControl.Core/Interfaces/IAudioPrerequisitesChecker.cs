using CloudControl.Core.Models;

namespace CloudControl.Core.Interfaces;

public interface IAudioPrerequisitesChecker
{
    AudioDiagnosticStatus Check();
}
