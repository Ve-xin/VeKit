namespace VeKit.Services
{
    public interface IFileDialogService
    {
        string? ShowSaveFileDialog(
            string title,
            string filter,
            string defaultFileName,
            string defaultExt,
            string? initialDirectory = null);
    }
}
