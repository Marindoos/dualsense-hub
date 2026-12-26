using Microsoft.Win32;

namespace DualSenseHub.App.Services;

public sealed class CompatibilityFilePicker : ICompatibilityFilePicker
{
    public string? PickJsonFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт каталога совместимости",
            Filter = "Каталог совместимости (*.json)|*.json|Все файлы (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
