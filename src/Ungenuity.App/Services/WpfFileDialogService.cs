using System.IO;
using Microsoft.Win32;

namespace Ungenuity.App.Services;

public sealed class WpfFileDialogService : IFileDialogService
{
    public string? PickWavFile(string? initialDirectory = null)
    {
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

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickExecutableFile(string executableFileName, string? initialDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executableFileName);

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

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
