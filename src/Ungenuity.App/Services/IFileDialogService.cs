namespace Ungenuity.App.Services;

public interface IFileDialogService
{
    string? PickWavFile(string? initialDirectory = null);

    string? PickExecutableFile(string executableFileName, string? initialDirectory = null) => null;
}
