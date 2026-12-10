using System;
using System.Diagnostics;
using System.Windows;

namespace VeKit.Services
{
    public sealed class WindowsShellService : IShellService
    {
        public void OpenFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("文件夹路径不能为空。", nameof(folderPath));

            Process.Start(new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true,
            });
        }

        public void RevealFileInExplorer(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("文件路径不能为空。", nameof(filePath));

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true,
            });
        }

        public void CopyTextToClipboard(string text)
        {
            Clipboard.SetText(text ?? string.Empty);
        }
    }
}
