using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace VeKit.Services
{
    public sealed class DiagnosticBundleService : IDiagnosticBundleService
    {
        private const int MaxRecentErrorScreenshots = 10;

        private static readonly string[] SensitiveKeyKeywords =
        [
            "password", "passwd", "pwd", "secret", "token", "apikey", "api_key",
            "cookie", "auth", "credential", "session", "privatekey", "email", "phone"
        ];

        private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".webp"
        };

        private static readonly JsonSerializerOptions PrettyJsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private static readonly Regex WindowsUserProfileRegex = new(
            @"(?i)([A-Z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/))([^\\/:*?""<>|\r\n]+)",
            RegexOptions.Compiled);

        private readonly IPathProvider _pathProvider;
        private readonly ILogger<DiagnosticBundleService> _logger;

        public DiagnosticBundleService(IPathProvider pathProvider, ILogger<DiagnosticBundleService> logger)
        {
            _pathProvider = pathProvider ?? throw new ArgumentNullException(nameof(pathProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task<DiagnosticBundleResult> ExportAsync(string outputZipPath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(outputZipPath))
                throw new ArgumentException("导出路径不能为空。", nameof(outputZipPath));

            return Task.Run(() => ExportCore(outputZipPath, ct), ct);
        }

        private DiagnosticBundleResult ExportCore(string outputZipPath, CancellationToken ct)
        {
            var fullOutputPath = Path.GetFullPath(outputZipPath);
            var parentDir = Path.GetDirectoryName(fullOutputPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            var includedEntries = new List<string>();
            var skippedItems = new List<string>();
            var tempZipPath = fullOutputPath + $".{Guid.NewGuid():N}.tmp";

            try
            {
                using (var zipStream = new FileStream(tempZipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
                {
                    AddMatchingTextFilesSanitized(
                        archive,
                        _pathProvider.LogsDirectory,
                        "*.jsonl",
                        "logs/",
                        includedEntries,
                        skippedItems,
                        ct);

                    AddMatchingTextFilesSanitized(
                        archive,
                        _pathProvider.LogsDirectory,
                        "crash-*.log",
                        "logs/",
                        includedEntries,
                        skippedItems,
                        ct);

                    var maaLogCandidates = new (string Path, string EntryName)[]
                    {
                        (Path.Combine(_pathProvider.ConfigDirectory, "debug", "maafw.log"), "maa/maafw.log"),
                        (Path.Combine(AppContext.BaseDirectory, ".cache", "debug", "maafw.log"), "maa/legacy_cache_maafw.log"),
                    };
                    foreach (var (path, entryName) in maaLogCandidates)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!File.Exists(path)) continue;
                        TryAddSanitizedTextFileShared(archive, path, entryName, includedEntries, skippedItems, ct);
                    }

                    AddRecentErrorScreenshots(archive, includedEntries, skippedItems, ct);

                    AddSanitizedSettings(archive, includedEntries, skippedItems, ct);

                    AddManifest(archive, includedEntries, skippedItems);
                }

                File.Move(tempZipPath, fullOutputPath, overwrite: true);
                var zipSize = new FileInfo(fullOutputPath).Length;

                _logger.LogInformation(
                    "已导出诊断日志包：{OutputZipPath}（共 {FileCount} 个文件，{ZipSizeBytes} 字节）",
                    fullOutputPath, includedEntries.Count, zipSize);

                return new DiagnosticBundleResult(fullOutputPath, includedEntries.Count, zipSize, includedEntries);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "导出诊断日志包失败：{OutputZipPath}", fullOutputPath);
                throw;
            }
            finally
            {
                if (File.Exists(tempZipPath))
                {
                    try { File.Delete(tempZipPath); }
                    catch { }
                }
            }
        }

        private static void AddMatchingTextFilesSanitized(
            ZipArchive archive,
            string directory,
            string pattern,
            string entryPrefix,
            List<string> includedEntries,
            List<string> skippedItems,
            CancellationToken ct)
        {
            if (!Directory.Exists(directory))
                return;

            var files = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc);

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var entryName = entryPrefix + Path.GetFileName(file);
                TryAddSanitizedTextFileShared(archive, file, entryName, includedEntries, skippedItems, ct);
            }
        }

        private void AddRecentErrorScreenshots(
            ZipArchive archive,
            List<string> includedEntries,
            List<string> skippedItems,
            CancellationToken ct)
        {
            var candidateDirs = new[]
            {
                Path.Combine(_pathProvider.ConfigDirectory, "debug", "on_error"),
                Path.Combine(AppContext.BaseDirectory, ".cache", "debug", "on_error"),
            };

            var recentImages = candidateDirs
                .Where(Directory.Exists)
                .SelectMany(dir => Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
                .Where(file => ImageExtensions.Contains(Path.GetExtension(file)))
                .Select(file => new FileInfo(file))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .Take(MaxRecentErrorScreenshots)
                .ToList();

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var image in recentImages)
            {
                ct.ThrowIfCancellationRequested();
                var fileName = image.Name;
                if (!usedNames.Add(fileName))
                    fileName = $"{Path.GetFileNameWithoutExtension(fileName)}_{image.LastWriteTimeUtc:HHmmssfff}{image.Extension}";

                TryAddFileShared(archive, image.FullName, "maa/on_error/" + fileName, includedEntries, skippedItems);
            }
        }

        private void AddSanitizedSettings(
            ZipArchive archive,
            List<string> includedEntries,
            List<string> skippedItems,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(_pathProvider.SettingsFilePath))
            {
                skippedItems.Add("config/settings.json (文件不存在)");
                return;
            }

            try
            {
                string rawContent;
                using (var fs = new FileStream(_pathProvider.SettingsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                {
                    rawContent = reader.ReadToEnd();
                }

                string entryName;
                string sanitizedContent;
                try
                {
                    var node = JsonNode.Parse(rawContent);
                    if (node is not null)
                    {
                        SanitizeJsonNode(node);
                        sanitizedContent = node.ToJsonString(PrettyJsonOptions);
                        entryName = "config/settings.sanitized.json";
                    }
                    else
                    {
                        sanitizedContent = "{}";
                        entryName = "config/settings.sanitized.json";
                    }
                }
                catch (JsonException)
                {
                    sanitizedContent = SanitizePlainText(rawContent);
                    entryName = "config/settings.sanitized.txt";
                }

                AddTextEntry(archive, entryName, sanitizedContent);
                includedEntries.Add(entryName);
            }
            catch (Exception ex)
            {
                skippedItems.Add($"config/settings.json (读取失败: {ex.Message})");
            }
        }

        private static void SanitizeJsonNode(JsonNode node)
        {
            if (node is JsonObject obj)
            {
                foreach (var key in obj.Select(kv => kv.Key).ToList())
                {
                    if (IsSensitiveKey(key))
                    {
                        obj[key] = "***REDACTED***";
                        continue;
                    }

                    var child = obj[key];
                    if (child is JsonValue val && val.TryGetValue<string>(out var strVal))
                    {
                        var masked = SanitizePlainText(strVal);
                        if (!string.Equals(masked, strVal, StringComparison.Ordinal))
                            obj[key] = masked;
                    }
                    else if (child is not null)
                    {
                        SanitizeJsonNode(child);
                    }
                }
            }
            else if (node is JsonArray array)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    var item = array[i];
                    if (item is JsonValue val && val.TryGetValue<string>(out var strVal))
                    {
                        var masked = SanitizePlainText(strVal);
                        if (!string.Equals(masked, strVal, StringComparison.Ordinal))
                            array[i] = masked;
                    }
                    else if (item is not null)
                    {
                        SanitizeJsonNode(item);
                    }
                }
            }
        }

        private static bool IsSensitiveKey(string key)
            => SensitiveKeyKeywords.Any(keyword => key.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        private static string SanitizePlainText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            var result = text;
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                result = result.Replace(userProfile, "<USER_PROFILE>", StringComparison.OrdinalIgnoreCase);
                result = result.Replace(userProfile.Replace("\\", "\\\\"), "<USER_PROFILE>", StringComparison.OrdinalIgnoreCase);
                result = result.Replace(userProfile.Replace('\\', '/'), "<USER_PROFILE>", StringComparison.OrdinalIgnoreCase);
            }

            result = WindowsUserProfileRegex.Replace(result, "$1<REDACTED_USER>");
            return result;
        }

        private static void AddManifest(
            ZipArchive archive,
            List<string> includedEntries,
            List<string> skippedItems)
        {
            var manifest = new
            {
                ExportedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"),
                AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown",
                Runtime = Environment.Version.ToString(),
                OS = Environment.OSVersion.ToString(),
                IncludedCount = includedEntries.Count,
                IncludedEntries = includedEntries,
                SkippedItems = skippedItems,
            };

            const string entryName = "manifest.json";
            AddTextEntry(archive, entryName, JsonSerializer.Serialize(manifest, PrettyJsonOptions));
            includedEntries.Add(entryName);
        }

        private static void TryAddSanitizedTextFileShared(
            ZipArchive archive,
            string sourceFilePath,
            string entryName,
            List<string> includedEntries,
            List<string> skippedItems,
            CancellationToken ct)
        {
            try
            {
                using var sourceStream = new FileStream(
                    sourceFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(sourceStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.WriteLine(SanitizePlainText(line));
                }

                includedEntries.Add(entryName);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                skippedItems.Add($"{entryName} (打包失败: {ex.Message})");
            }
        }

        private static void TryAddFileShared(
            ZipArchive archive,
            string sourceFilePath,
            string entryName,
            List<string> includedEntries,
            List<string> skippedItems)
        {
            try
            {
                using var sourceStream = new FileStream(
                    sourceFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                using var targetStream = entry.Open();
                sourceStream.CopyTo(targetStream);
                includedEntries.Add(entryName);
            }
            catch (Exception ex)
            {
                skippedItems.Add($"{entryName} (打包失败: {ex.Message})");
            }
        }

        private static void AddTextEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
    }
}
