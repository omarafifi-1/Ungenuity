using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IAudioPrerequisitesChecker
{
    AudioDiagnosticStatus Check();
}
