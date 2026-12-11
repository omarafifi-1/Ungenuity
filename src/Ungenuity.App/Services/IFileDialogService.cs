namespace Ungenuity.App.Services;

public interface IFileDialogService
{
    string? PickWavFile(string? initialDirectory = null);
}
