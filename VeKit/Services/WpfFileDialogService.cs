using Microsoft.Win32;

namespace VeKit.Services
{
    public sealed class WpfFileDialogService : IFileDialogService
    {
        public string? ShowSaveFileDialog(
            string title,
            string filter,
            string defaultFileName,
            string defaultExt,
            string? initialDirectory = null)
        {
            var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = filter,
                FileName = defaultFileName,
                AddExtension = true,
                DefaultExt = defaultExt,
            };

            if (!string.IsNullOrWhiteSpace(initialDirectory))
                dialog.InitialDirectory = initialDirectory;

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }
    }
}
