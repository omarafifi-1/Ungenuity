using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IAppSettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}
