using Microsoft.Win32;
using Zonix.Audio;

namespace Zonix.Services;

/// <summary>Asks you to choose files. An empty answer means you cancelled.</summary>
public interface IFilePicker
{
    IReadOnlyList<string> PickSounds(bool allowSeveral);

    string? PickPicture();
}

public sealed class FilePicker : IFilePicker
{
    public IReadOnlyList<string> PickSounds(bool allowSeveral)
    {
        var dialog = new OpenFileDialog
        {
            Title = allowSeveral ? "Add sounds" : "Choose a sound",
            Filter = $"Sounds|{string.Join(";", SoundFile.Extensions.Select(extension => "*" + extension))}",
            Multiselect = allowSeveral,
        };
        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }

    public string? PickPicture()
    {
        var dialog = new OpenFileDialog { Title = "Choose a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
