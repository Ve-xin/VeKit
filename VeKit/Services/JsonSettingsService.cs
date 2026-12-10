using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using VeKit.Controls;
using VeKit.Models;

namespace VeKit.Services
{
    public sealed class JsonSettingsService : ISettingsService
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
        };

        private readonly IPathProvider _pathProvider;
        private readonly ILogger<JsonSettingsService> _logger;
        private readonly object _sync = new();

        public event Action<UserSettings>? SettingsChanged;

        public JsonSettingsService(IPathProvider pathProvider, ILogger<JsonSettingsService> logger)
        {
            _pathProvider = pathProvider ?? throw new ArgumentNullException(nameof(pathProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public UserSettings? Load()
        {
            lock (_sync)
            {
                if (!File.Exists(_pathProvider.SettingsFilePath))
                    return null;

                try
                {
                    var json = File.ReadAllText(_pathProvider.SettingsFilePath, Encoding.UTF8);
                    var parsed = JsonSerializer.Deserialize<UserSettings>(json, SerializerOptions);
                    if (parsed is null)
                    {
                        BackupCorruptSettings(null);
                        var fallback = UserSettings.CreateDefault();
                        SaveCore(fallback);
                        return fallback;
                    }

                    return parsed;
                }
                catch (JsonException ex)
                {
                    BackupCorruptSettings(ex);
                    var fallback = UserSettings.CreateDefault();
                    try
                    {
                        SaveCore(fallback);
                    }
                    catch (Exception saveEx)
                    {
                        _logger.LogWarning(saveEx, "配置文件损坏回退后写回默认配置失败");
                    }

                    return fallback;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "读取用户配置文件失败：{SettingsFilePath}", _pathProvider.SettingsFilePath);
                    throw;
                }
            }
        }

        public void Save(UserSettings settings)
        {
            if (settings is null)
                throw new ArgumentNullException(nameof(settings));

            lock (_sync)
            {
                SaveCore(settings);
            }

            SettingsChanged?.Invoke(settings);
        }

        public void NotifySettingsChanged(UserSettings settings)
        {
            if (settings is null)
                throw new ArgumentNullException(nameof(settings));

            SettingsChanged?.Invoke(settings);
        }

        private void SaveCore(UserSettings settings)
        {
            _pathProvider.EnsureDirectory(_pathProvider.ConfigDirectory);
            var json = JsonSerializer.Serialize(settings, SerializerOptions);
            var tempPath = _pathProvider.SettingsFilePath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, json, Encoding.UTF8);
                File.Move(tempPath, _pathProvider.SettingsFilePath, overwrite: true);
                _logger.LogInformation(
                    "用户配置已保存（Theme={Theme}, MinimizeToTray={MinimizeToTray}, AgreementAccepted={AgreementAccepted}）",
                    settings.Theme, settings.MinimizeToTray, settings.AgreementAccepted);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "保存用户配置文件失败：{SettingsFilePath}", _pathProvider.SettingsFilePath);
                throw;
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        private void BackupCorruptSettings(Exception? cause)
        {
            var corruptPath = Path.Combine(_pathProvider.ConfigDirectory, "settings.json.corrupt");
            try
            {
                if (File.Exists(_pathProvider.SettingsFilePath))
                    File.Move(_pathProvider.SettingsFilePath, corruptPath, overwrite: true);

                _logger.LogWarning(
                    cause,
                    "检测到配置文件损坏，已备份至 {CorruptPath} 并回退至默认设置",
                    corruptPath);
            }
            catch (Exception backupEx)
            {
                _logger.LogWarning(
                    backupEx,
                    "备份损坏配置文件至 {CorruptPath} 失败，已回退至默认设置",
                    corruptPath);
            }
        }

        public bool HasAcceptedAgreement()
        {
            var settings = Load();
            if (settings is null)
                return false;

            if (string.Equals(settings.AcceptedAgreementVersion, AgreementContent.CurrentVersion, StringComparison.Ordinal))
                return true;

            return string.IsNullOrEmpty(settings.AcceptedAgreementVersion)
                && settings.AgreementAccepted
                && string.Equals(AgreementContent.CurrentVersion, "1.0", StringComparison.Ordinal);
        }

        public void MarkAgreementAccepted()
        {
            var settings = Load() ?? UserSettings.CreateDefault();
            settings.AgreementAccepted = true;
            settings.AcceptedAgreementVersion = AgreementContent.CurrentVersion;
            Save(settings);
        }
    }
}
