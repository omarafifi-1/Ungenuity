using System.IO;
using Microsoft.Win32;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Services;

public sealed class WpfFileDialogService : IFileDialogService
{
    public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string?>(cancellationToken);
        }

        string defaultDir = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
            ? initialDirectory
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "EqualizerAPO",
                "config",
                "HeSuVi");

        var dialog = new OpenFileDialog
        {
            Title = "Select HeSuVi HRTF Convolution WAV File",
            Filter = "HRTF Convolution WAV (*.wav)|*.wav|All Files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (Directory.Exists(defaultDir))
        {
            dialog.InitialDirectory = defaultDir;
        }

        string? result = dialog.ShowDialog() == true ? dialog.FileName : null;
        return Task.FromResult(result);
    }

    public Task<string?> PickExecutableFileAsync(
        string executableFileName,
        string? initialDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executableFileName);

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string?>(cancellationToken);
        }

        var dialog = new OpenFileDialog
        {
            Title = $"Locate {executableFileName}",
            Filter = $"{executableFileName}|{executableFileName}|Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        string? result = dialog.ShowDialog() == true ? dialog.FileName : null;
        return Task.FromResult(result);
    }
}
