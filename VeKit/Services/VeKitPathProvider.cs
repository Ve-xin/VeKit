using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace VeKit.Services
{
    public sealed class VeKitPathProvider : IPathProvider
    {
        private readonly string _bundledTemplatesDirectory;

        public string AppDataDirectory { get; }
        public string LogsDirectory { get; }
        public string TemplateDirectory { get; }
        public string ConfigDirectory { get; }
        public string SettingsFilePath { get; }
        public string MaaOptionsDirectory { get; }

        public VeKitPathProvider(string? appDataDirectory = null, string? bundledTemplatesDirectory = null)
        {
            AppDataDirectory = string.IsNullOrWhiteSpace(appDataDirectory)
                ? VeKitPaths.AppDataDirectory
                : Path.GetFullPath(appDataDirectory);
            LogsDirectory = Path.Combine(AppDataDirectory, "Logs");
            TemplateDirectory = Path.Combine(AppDataDirectory, "Template");
            ConfigDirectory = Path.Combine(AppDataDirectory, "Config");
            SettingsFilePath = Path.Combine(ConfigDirectory, "settings.json");
            MaaOptionsDirectory = Path.Combine(ConfigDirectory, "config");

            _bundledTemplatesDirectory = string.IsNullOrWhiteSpace(bundledTemplatesDirectory)
                ? Path.Combine(AppContext.BaseDirectory, "VeKitBundle")
                : Path.GetFullPath(bundledTemplatesDirectory);
        }

        public IReadOnlyList<string> InitializeStorage()
        {
            EnsureDirectory(AppDataDirectory);
            EnsureDirectory(LogsDirectory);
            EnsureDirectory(TemplateDirectory);
            EnsureDirectory(ConfigDirectory);

            var notices = new List<string>();
            if (string.Equals(AppDataDirectory, VeKitPaths.AppDataDirectory, StringComparison.OrdinalIgnoreCase))
            {
                MigrateSettings(notices);
                MigrateMaaOptions(notices);
                MigrateTemplates(notices);
            }
            SynchronizeBundledTemplates(notices);
            return notices;
        }

        public void EnsureDirectory(string path) => VeKitPaths.EnsureDirectory(path);

        public void ClearStorage()
        {
            if (!Directory.Exists(AppDataDirectory)) return;

            ClearDirectoryContents(AppDataDirectory, ignoreLockedFiles: true);
        }

        private static void ClearDirectoryContents(string directory, bool ignoreLockedFiles)
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException) when (ignoreLockedFiles)
                {
                }
            }

            foreach (var subDir in Directory.EnumerateDirectories(directory))
            {
                ClearDirectoryContents(subDir, ignoreLockedFiles);
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                        Directory.Delete(subDir, recursive: false);
                }
                catch (IOException) when (ignoreLockedFiles)
                {
                }
            }
        }

        private void MigrateSettings(List<string> notices)
        {
            var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(roamingAppData)) return;

            var legacySettings = Path.Combine(roamingAppData, "VeKit", "settings.json");
            if (!File.Exists(legacySettings) || File.Exists(SettingsFilePath)) return;

            try
            {
                File.Copy(legacySettings, SettingsFilePath);
                notices.Add("已将旧版程序设置迁移到新的 Config 目录；旧文件仍保留。 ");
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException($"迁移旧版程序设置失败：{legacySettings}", ex);
            }
            catch (IOException ex)
            {
                throw new IOException($"迁移旧版程序设置失败：{legacySettings}。{ex.Message}", ex);
            }
        }

        private void MigrateMaaOptions(List<string> notices)
        {
            var legacyOptions = Path.Combine(AppContext.BaseDirectory, ".cache", "config", "maa_option.json");
            if (!File.Exists(legacyOptions)) return;

            EnsureDirectory(MaaOptionsDirectory);
            var target = Path.Combine(MaaOptionsDirectory, "maa_option.json");
            if (File.Exists(target)) return;

            try
            {
                File.Copy(legacyOptions, target);
                notices.Add("已将旧版 MAA 程序选项迁移到新的 Config 目录；旧文件仍保留。");
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException($"迁移旧版 MAA 设置失败：{legacyOptions}", ex);
            }
            catch (IOException ex)
            {
                throw new IOException($"迁移旧版 MAA 设置失败：{legacyOptions}。{ex.Message}", ex);
            }
        }

        private void MigrateTemplates(List<string> notices)
        {
            var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var legacyDirectories = new List<string>();
            if (!string.IsNullOrWhiteSpace(roamingAppData))
            {
                legacyDirectories.Add(Path.Combine(roamingAppData, "VeKit", "Template"));
                legacyDirectories.Add(Path.Combine(roamingAppData, "VeKit", "Templates"));
            }
            legacyDirectories.Add(Path.Combine(AppContext.BaseDirectory, "Template"));

            foreach (var legacyDirectory in legacyDirectories)
            {
                if (!Directory.Exists(legacyDirectory)) continue;
                var copiedFiles = CopyDirectoryFilesIfMissing(legacyDirectory, TemplateDirectory);
                if (copiedFiles > 0)
                    notices.Add($"已检测并迁移旧模板目录：{legacyDirectory}；原目录仍保留。");
            }
        }

        private void SynchronizeBundledTemplates(List<string> notices)
        {
            if (!Directory.Exists(_bundledTemplatesDirectory))
                throw new DirectoryNotFoundException($"未找到随程序发布的模板资源目录：{_bundledTemplatesDirectory}");

            var updatedFiles = new List<string>();
            foreach (var sourceFile in Directory.EnumerateFiles(_bundledTemplatesDirectory, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(_bundledTemplatesDirectory, sourceFile);
                var destinationFile = Path.Combine(TemplateDirectory, relativePath);
                var sourceInfo = new FileInfo(sourceFile);
                if (File.Exists(destinationFile))
                {
                    var destinationInfo = new FileInfo(destinationFile);
                    if (destinationInfo.Length == sourceInfo.Length
                        && destinationInfo.LastWriteTimeUtc == sourceInfo.LastWriteTimeUtc)
                    {
                        continue;
                    }
                }

                var sourceHash = GetFileHash(sourceFile);
                if (File.Exists(destinationFile)
                    && CryptographicOperations.FixedTimeEquals(sourceHash, GetFileHash(destinationFile)))
                {
                    try { File.SetLastWriteTimeUtc(destinationFile, sourceInfo.LastWriteTimeUtc); }
                    catch (IOException) { }
                    continue;
                }

                var destinationParent = Path.GetDirectoryName(destinationFile);
                if (!string.IsNullOrEmpty(destinationParent)) EnsureDirectory(destinationParent);

                var temporaryFile = destinationFile + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.Copy(sourceFile, temporaryFile);
                    if (!CryptographicOperations.FixedTimeEquals(sourceHash, GetFileHash(temporaryFile)))
                        throw new IOException($"模板文件复制后的 SHA-256 校验失败：{relativePath}");

                    File.SetLastWriteTimeUtc(temporaryFile, sourceInfo.LastWriteTimeUtc);
                    File.Move(temporaryFile, destinationFile, overwrite: true);
                    updatedFiles.Add($"{relativePath} [{Convert.ToHexString(sourceHash)[..12]}]");
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new IOException($"更新模板文件失败，检查目录权限：{destinationFile}", ex);
                }
                catch (IOException ex)
                {
                    throw new IOException($"更新模板文件失败：{destinationFile}。{ex.Message}", ex);
                }
                finally
                {
                    if (File.Exists(temporaryFile)) File.Delete(temporaryFile);
                }
            }

            if (updatedFiles.Count > 0)
            {
                notices.Add($"已将 {updatedFiles.Count} 个更新的模板文件同步到活动目录 {TemplateDirectory}：{string.Join(", ", updatedFiles)}");
            }
        }

        private static byte[] GetFileHash(string path)
        {
            using var stream = File.OpenRead(path);
            return SHA256.HashData(stream);
        }

        private int CopyDirectoryFilesIfMissing(string sourceDirectory, string destinationDirectory)
        {
            var copiedFiles = 0;
            foreach (var sourceFile in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourceDirectory, sourceFile);
                var destinationFile = Path.Combine(destinationDirectory, relativePath);
                if (File.Exists(destinationFile)) continue;

                var destinationParent = Path.GetDirectoryName(destinationFile);
                if (!string.IsNullOrEmpty(destinationParent)) EnsureDirectory(destinationParent);

                try
                {
                    File.Copy(sourceFile, destinationFile);
                    copiedFiles++;
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new IOException($"复制模板文件失败：{destinationFile}", ex);
                }
                catch (IOException ex)
                {
                    throw new IOException($"复制模板文件失败：{destinationFile}。{ex.Message}", ex);
                }
            }

            return copiedFiles;
        }
    }
}
