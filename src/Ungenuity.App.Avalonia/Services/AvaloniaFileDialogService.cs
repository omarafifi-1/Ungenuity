using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Avalonia.Services;

public sealed class AvaloniaFileDialogService : IFileDialogService
{
    private readonly Func<TopLevel?> _topLevelProvider;

    public AvaloniaFileDialogService(Func<TopLevel?> topLevelProvider)
    {
        _topLevelProvider = topLevelProvider ?? throw new ArgumentNullException(nameof(topLevelProvider));
    }

    public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default)
    {
        string? defaultDir = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
            ? initialDirectory
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "EqualizerAPO",
                "config",
                "HeSuVi");

        return PickSingleFileAsync(
            title: "Select HeSuVi HRTF Convolution WAV File",
            initialDirectory: Directory.Exists(defaultDir) ? defaultDir : null,
            fileTypes:
            [
                new FilePickerFileType("HRTF Convolution WAV") { Patterns = ["*.wav"] },
                FilePickerFileTypes.All,
            ],
            cancellationToken);
    }

    public Task<string?> PickExecutableFileAsync(
        string executableFileName,
        string? initialDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executableFileName);

        return PickSingleFileAsync(
            title: $"Locate {executableFileName}",
            initialDirectory: !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
                ? initialDirectory
                : null,
            fileTypes:
            [
                new FilePickerFileType(executableFileName) { Patterns = [executableFileName, "*.exe"] },
                FilePickerFileTypes.All,
            ],
            cancellationToken);
    }

    private async Task<string?> PickSingleFileAsync(
        string title,
        string? initialDirectory,
        IReadOnlyList<FilePickerFileType> fileTypes,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || global::Avalonia.Application.Current is null)
        {
            return null;
        }

        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            TopLevel? topLevel = _topLevelProvider();
            IStorageProvider? storage = topLevel?.StorageProvider;
            if (storage is null || !storage.CanOpen)
            {
                return null;
            }

            IStorageFolder? startFolder = null;
            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                startFolder = await storage.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(initialDirectory)));
            }

            IReadOnlyList<IStorageFile> picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                SuggestedStartLocation = startFolder,
                FileTypeFilter = fileTypes,
            });

            return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        });
    }
}
