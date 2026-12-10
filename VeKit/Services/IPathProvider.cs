using System.Collections.Generic;

namespace VeKit.Services
{
    public interface IPathProvider
    {
        string AppDataDirectory { get; }
        string LogsDirectory { get; }
        string TemplateDirectory { get; }
        string ConfigDirectory { get; }
        string SettingsFilePath { get; }
        string MaaOptionsDirectory { get; }

        IReadOnlyList<string> InitializeStorage();
        void EnsureDirectory(string path);
        void ClearStorage();
    }
}
