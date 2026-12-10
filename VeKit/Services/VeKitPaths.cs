using System.IO;
using System.Security.Cryptography;

namespace VeKit.Services
{
    public static class VeKitPaths
    {
        public static string AppDataDirectory { get; } = GetAppDataDirectory();
        public static string LogsDirectory { get; } = Path.Combine(AppDataDirectory, "Logs");
        public static string TemplateDirectory { get; } = Path.Combine(AppDataDirectory, "Template");
        public static string ConfigDirectory { get; } = Path.Combine(AppDataDirectory, "Config");
        public static string SettingsFilePath { get; } = Path.Combine(ConfigDirectory, "settings.json");
        public static string MaaOptionsDirectory { get; } = Path.Combine(ConfigDirectory, "config");

        public static IReadOnlyList<string> InitializeStorage()
        {
            EnsureDirectory(AppDataDirectory);
            EnsureDirectory(LogsDirectory);
            EnsureDirectory(TemplateDirectory);
            EnsureDirectory(ConfigDirectory);

            var notices = new List<string>();
            MigrateSettings(notices);
            MigrateMaaOptions(notices);
            MigrateTemplates(notices);
            SynchronizeBundledTemplates(notices);
            return notices;
        }

        public static void EnsureDirectory(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException($"没有权限创建或访问目录：{path}", ex);
            }
            catch (IOException ex)
            {
                throw new IOException($"创建或访问目录失败：{path}。{ex.Message}", ex);
            }
        }

        public static void ClearStorage()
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

        private static string GetAppDataDirectory()
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
                throw new InvalidOperationException("无法获取当前用户的 LocalApplicationData 目录。");

            return Path.Combine(localAppData, "VeKit");
        }

        private static void MigrateSettings(List<string> notices)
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

        private static void MigrateMaaOptions(List<string> notices)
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

        private static void MigrateTemplates(List<string> notices)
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

        private static void SynchronizeBundledTemplates(List<string> notices)
        {
            var bundledDirectory = Path.Combine(AppContext.BaseDirectory, "VeKitBundle");
            if (!Directory.Exists(bundledDirectory))
                throw new DirectoryNotFoundException($"未找到随程序发布的模板资源目录：{bundledDirectory}");

            var updatedFiles = new List<string>();
            foreach (var sourceFile in Directory.EnumerateFiles(bundledDirectory, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(bundledDirectory, sourceFile);
                var destinationFile = Path.Combine(TemplateDirectory, relativePath);
                var sourceHash = GetFileHash(sourceFile);
                if (File.Exists(destinationFile)
                    && CryptographicOperations.FixedTimeEquals(sourceHash, GetFileHash(destinationFile)))
                    continue;

                var destinationParent = Path.GetDirectoryName(destinationFile);
                if (!string.IsNullOrEmpty(destinationParent)) EnsureDirectory(destinationParent);

                var temporaryFile = destinationFile + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.Copy(sourceFile, temporaryFile);
                    if (!CryptographicOperations.FixedTimeEquals(sourceHash, GetFileHash(temporaryFile)))
                        throw new IOException($"模板文件复制后的 SHA-256 校验失败：{relativePath}");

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

        private static int CopyDirectoryFilesIfMissing(string sourceDirectory, string destinationDirectory)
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
