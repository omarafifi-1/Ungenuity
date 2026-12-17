using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class ProfileMenuItemViewModel : ObservableObject
{
    public ProfileMenuItemViewModel(string id, string name, bool isActive, IRelayCommand selectCommand)
    {
        Id = id;
        Name = name;
        IsActive = isActive;
        SelectCommand = selectCommand;
    }

    public string Id { get; }

    public string Name { get; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    public IRelayCommand SelectCommand { get; }
}
