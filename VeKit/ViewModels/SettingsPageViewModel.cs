using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VeKit.Models;
using VeKit.Services;
using ThemeMode = VeKit.Services.ThemeMode;

namespace VeKit.ViewModels
{
    public sealed class LibraryInfo
    {
        public string Name { get; init; } = "";
        public string Version { get; init; } = "—";
        public string License { get; init; } = "";
        public string Description { get; init; } = "";
    }

    public sealed partial class SettingsPageViewModel : ObservableObject
    {
        private readonly ISettingsService _settingsService;
        private readonly IDiagnosticBundleService _diagnosticBundleService;
        private readonly IAppLifecycleService _appLifecycleService;
        private readonly IDeviceService _deviceService;
        private readonly HomePageViewModel _homePageViewModel;
        private readonly IThemeService _themeService;
        private readonly IPathProvider _pathProvider;
        private readonly ILogService _logService;
        private readonly IDialogService _dialogService;
        private readonly IFileDialogService _fileDialogService;
        private readonly IShellService _shellService;
        private readonly ILogger<SettingsPageViewModel> _logger;

        private bool _suppressAutoSave;

        [ObservableProperty]
        private int _selectedThemeIndex;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(MinimizeToTaskbar))]
        private bool _minimizeToTray;

        [ObservableProperty]
        private bool _showDebugLogs;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ExportDiagnosticsButtonText))]
        [NotifyCanExecuteChangedFor(nameof(ExportDiagnosticsCommand))]
        private bool _isExportingDiagnostics;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ClearCacheCommand))]
        private bool _isClearingCache;

        public bool MinimizeToTaskbar
        {
            get => !MinimizeToTray;
            set
            {
                if (value && MinimizeToTray)
                    MinimizeToTray = false;
            }
        }

        public string LogDirectoryPath { get; }
        public string ExportDiagnosticsButtonText => IsExportingDiagnostics ? "正在打包…" : "一键打包诊断日志（zip）";
        public IReadOnlyList<LibraryInfo> Libraries { get; }

        public SettingsPageViewModel(
            ISettingsService settingsService,
            IDiagnosticBundleService diagnosticBundleService,
            IAppLifecycleService appLifecycleService,
            IDeviceService deviceService,
            HomePageViewModel homePageViewModel,
            IThemeService themeService,
            IPathProvider pathProvider,
            ILogService logService,
            IDialogService dialogService,
            IFileDialogService fileDialogService,
            IShellService shellService,
            ILogger<SettingsPageViewModel> logger)
        {
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            _diagnosticBundleService = diagnosticBundleService ?? throw new ArgumentNullException(nameof(diagnosticBundleService));
            _appLifecycleService = appLifecycleService ?? throw new ArgumentNullException(nameof(appLifecycleService));
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _homePageViewModel = homePageViewModel ?? throw new ArgumentNullException(nameof(homePageViewModel));
            _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
            _pathProvider = pathProvider ?? throw new ArgumentNullException(nameof(pathProvider));
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
            _shellService = shellService ?? throw new ArgumentNullException(nameof(shellService));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            LogDirectoryPath = Path.GetFullPath(_pathProvider.LogsDirectory);
            Libraries = BuildLibraries();

            LoadSettings();
        }

        partial void OnSelectedThemeIndexChanged(int value)
        {
            if (_suppressAutoSave) return;

            var mode = IndexToThemeMode(value);
            _themeService.Apply(mode);
            PersistInterfacePreferences(mode, MinimizeToTray, ShowDebugLogs, "切换应用主题");
        }

        partial void OnMinimizeToTrayChanged(bool value)
        {
            if (_suppressAutoSave) return;

            PersistInterfacePreferences(IndexToThemeMode(SelectedThemeIndex), value, ShowDebugLogs, "切换最小化行为");
        }

        partial void OnShowDebugLogsChanged(bool value)
        {
            if (_suppressAutoSave) return;

            _logService.DebugLogEnabled = value;
            PersistInterfacePreferences(IndexToThemeMode(SelectedThemeIndex), MinimizeToTray, value, "切换调试日志显示");
        }

        private bool CanExportDiagnostics() => !IsExportingDiagnostics;

        [RelayCommand(CanExecute = nameof(CanExportDiagnostics))]
        private async Task ExportDiagnosticsAsync()
        {
            var outputPath = _fileDialogService.ShowSaveFileDialog(
                title: "导出 VeKit 诊断日志包",
                filter: "ZIP 压缩包 (*.zip)|*.zip",
                defaultFileName: $"VeKit-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                defaultExt: ".zip",
                initialDirectory: Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

            if (string.IsNullOrWhiteSpace(outputPath))
                return;

            IsExportingDiagnostics = true;
            try
            {
                var result = await _diagnosticBundleService.ExportAsync(outputPath);
                var sizeKb = Math.Max(1, result.ZipSizeBytes / 1024);

                var openFolder = _dialogService.Confirm(
                    $"诊断日志包已导出成功（包含 {result.IncludedFileCount} 个文件，约 {sizeKb} KB）。\n\n保存路径：\n{result.OutputZipPath}\n\n是否立即在资源管理器中定位该文件？",
                    "导出成功",
                    okText: "打开位置",
                    cancelText: "完成");

                if (openFolder)
                    _shellService.RevealFileInExplorer(result.OutputZipPath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "一键打包诊断日志失败");
                _dialogService.ShowError($"打包诊断日志失败：{ex.Message}", "导出失败");
            }
            finally
            {
                IsExportingDiagnostics = false;
            }
        }

        [RelayCommand]
        private void OpenLogDirectory()
        {
            try
            {
                _pathProvider.EnsureDirectory(_pathProvider.LogsDirectory);
                _shellService.OpenFolder(_pathProvider.LogsDirectory);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "打开日志文件夹失败");
                _dialogService.ShowError(
                    $"无法打开日志文件夹。请检查目录权限后重试。\n\n{ex.Message}",
                    "打开失败");
            }
        }

        [RelayCommand]
        private void CopyLogDirectory()
        {
            try
            {
                _pathProvider.EnsureDirectory(_pathProvider.LogsDirectory);
                _shellService.CopyTextToClipboard(Path.GetFullPath(_pathProvider.LogsDirectory));
                _dialogService.ShowSuccess("日志目录路径已复制到剪贴板。", "复制成功");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "复制日志目录路径失败");
                _dialogService.ShowError(
                    $"无法复制日志目录路径。请检查目录权限后重试。\n\n{ex.Message}",
                    "复制失败");
            }
        }

        private bool CanClearCache() => !IsClearingCache;

        [RelayCommand(CanExecute = nameof(CanClearCache))]
        private async Task ClearCacheAsync()
        {
            if (_homePageViewModel.IsRunningTasks || _homePageViewModel.IsScanning)
            {
                _dialogService.ShowWarning(
                    "当前正在执行自动化任务或扫描模拟器，请先停止任务后再清空程序缓存。",
                    "无法清空缓存");
                return;
            }

            if (!_dialogService.Confirm(
                    "此操作会删除 VeKit 数据目录中的所有文件，包括 Config 配置（程序设置和 MAA 选项）、日志和模板，且无法撤销。确定继续吗？",
                    "清空程序缓存", "清空", "取消"))
                return;

            if (_homePageViewModel.IsRunningTasks || _homePageViewModel.IsScanning)
            {
                _dialogService.ShowWarning(
                    "检测到任务或扫描已启动，已取消清空程序缓存。",
                    "无法清空缓存");
                return;
            }

            IsClearingCache = true;
            try
            {
                try
                {
                    _pathProvider.ClearStorage();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "清理程序缓存失败");
                    _dialogService.ShowError($"清理程序缓存失败：{ex.Message}", "清理失败");
                    return;
                }

                var shouldRestart = _dialogService.Confirm(
                    "程序缓存已清理。建议立即重启程序以重新初始化数据，是否现在重启？",
                    "清理完成", "立即重启", "稍后");

                if (shouldRestart)
                {
                    try
                    {
                        var restarted = await _appLifecycleService.RequestRestartAsync(
                            confirmIfRunningTasks: true,
                            shutdownTimeout: TimeSpan.FromSeconds(5));
                        if (restarted)
                            return;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "清理缓存后重启程序失败");
                        _dialogService.ShowError($"无法重启程序，请手动关闭并重新启动。\n\n{ex.Message}", "重启失败");
                        return;
                    }
                }

                try
                {
                    _pathProvider.InitializeStorage();
                    await _deviceService.ResetInitializationStateAsync();
                    ApplyToState(UserSettings.CreateDefault());
                    _logger.LogInformation("清理缓存后用户选择暂不重启，已自动恢复数据与模板目录并重置工具包初始化状态：{TemplateDirectory}",
                        _pathProvider.TemplateDirectory);
                    _dialogService.ShowInfo(
                        "已自动恢复模板与数据目录，并重置 MAA 工具包初始化状态（下次扫描将自动重建配置）；如需重新确认协议或彻底重载日志状态，请稍后重启程序。",
                        "已恢复运行环境");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "清理缓存后自动重新初始化数据目录失败");
                    _dialogService.ShowWarning(
                        $"重新初始化模板目录失败，请立即手动重启程序。\n\n{ex.Message}",
                        "需要重启");
                }
            }
            finally
            {
                IsClearingCache = false;
            }
        }

        [RelayCommand]
        private void ResetDefaults()
        {
            if (!_dialogService.Confirm(
                    "确定将应用主题与最小化行为恢复为默认设置吗？恢复后将立即生效并自动保存。",
                    "恢复默认设置",
                    okText: "恢复默认",
                    cancelText: "取消"))
                return;

            var defaults = UserSettings.CreateDefault();
            ApplyToState(defaults);

            if (PersistInterfacePreferences(_themeService.Parse(defaults.Theme), defaults.MinimizeToTray, defaults.ShowDebugLogs, "恢复默认设置"))
            {
                _dialogService.ShowSuccess("已恢复默认设置并保存。", "恢复成功");
            }
            else
            {
                _dialogService.ShowWarning("已恢复默认设置并在当前会话生效，但写入配置文件失败。", "保存失败");
            }
        }

        private void LoadSettings()
        {
            try
            {
                var cfg = _settingsService.Load();
                if (cfg is not null)
                {
                    ApplyToState(cfg);
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "设置页读取配置失败，已回退至默认值");
                _dialogService.ShowWarning(
                    $"读取配置失败，已使用默认值。\n\n{ex.Message}",
                    "读取失败");
            }

            ApplyToState(UserSettings.CreateDefault());
        }

        private void ApplyToState(UserSettings cfg)
        {
            _suppressAutoSave = true;
            try
            {
                SelectedThemeIndex = cfg.Theme switch
                {
                    "Light" => 1,
                    "Dark" => 2,
                    _ => 0,
                };
                MinimizeToTray = cfg.MinimizeToTray;
                ShowDebugLogs = cfg.ShowDebugLogs;
            }
            finally
            {
                _suppressAutoSave = false;
            }

            _logService.DebugLogEnabled = cfg.ShowDebugLogs;
            _themeService.Apply(_themeService.Parse(cfg.Theme));
            _settingsService.NotifySettingsChanged(cfg);
        }

        private bool PersistInterfacePreferences(ThemeMode themeMode, bool minimizeToTray, bool showDebugLogs, string actionName)
        {
            var themeConfig = _themeService.ToConfigString(themeMode);
            try
            {
                var cfg = _settingsService.Load() ?? UserSettings.CreateDefault();
                cfg.Theme = themeConfig;
                cfg.MinimizeToTray = minimizeToTray;
                cfg.ShowDebugLogs = showDebugLogs;
                _settingsService.Save(cfg);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "{ActionName}时自动保存失败，已仅在当前会话生效", actionName);
                _settingsService.NotifySettingsChanged(new UserSettings
                {
                    Theme = themeConfig,
                    MinimizeToTray = minimizeToTray,
                    ShowDebugLogs = showDebugLogs,
                });
                return false;
            }
        }

        private static ThemeMode IndexToThemeMode(int index) => index switch
        {
            1 => ThemeMode.Light,
            2 => ThemeMode.Dark,
            _ => ThemeMode.System,
        };

        private static IReadOnlyList<LibraryInfo> BuildLibraries() =>
        [
            new()
            {
                Name = "HandyControls",
                Version = GetAssemblyVersion("HandyControl") ?? "—",
                License = "MIT",
                Description = "WPF 控件与主题库（HandyControl 社区分支），提供窗口、托盘图标与主题组件。",
            },
            new()
            {
                Name = "CommunityToolkit.Mvvm",
                Version = GetAssemblyVersion("CommunityToolkit.Mvvm") ?? "—",
                License = "MIT",
                Description = "MVVM 源生成器与基础类型，简化 ViewModel 属性与命令声明。",
            },
            new()
            {
                Name = "MaaFramework.Binding",
                Version = GetAssemblyVersion("MaaFramework.Binding") ?? "—",
                License = "LGPL-3.0",
                Description = "MAA 框架的 .NET 绑定，用于模拟器识别、ADB 控制与图像识别管线执行。",
            },
            new()
            {
                Name = "Microsoft.Extensions.DependencyInjection / Logging",
                Version = GetAssemblyVersion("Microsoft.Extensions.DependencyInjection") ?? "—",
                License = "MIT",
                Description = ".NET 官方依赖注入容器与统一日志抽象框架。",
            },
            new()
            {
                Name = "Serilog (+ Sinks.Async / Sinks.File)",
                Version = GetAssemblyVersion("Serilog") ?? "—",
                License = "Apache-2.0",
                Description = "结构化日志库，提供有界异步文件落盘与按天/按大小日志滚动清理。",
            },
        ];

        private static string? GetAssemblyVersion(string name)
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == name);

            if (asm is null)
            {
                try { asm = Assembly.Load(name); }
                catch { }
            }

            return asm?.GetName().Version?.ToString(3);
        }
    }
}
