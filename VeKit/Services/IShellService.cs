namespace VeKit.Services
{
    public interface IShellService
    {
        void OpenFolder(string folderPath);
        void RevealFileInExplorer(string filePath);
        void CopyTextToClipboard(string text);
    }
}
