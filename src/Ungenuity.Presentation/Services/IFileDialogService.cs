namespace Ungenuity.Presentation.Services;

public interface IFileDialogService
{
    Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default);

    Task<string?> PickExecutableFileAsync(
        string executableFileName,
        string? initialDirectory = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}
