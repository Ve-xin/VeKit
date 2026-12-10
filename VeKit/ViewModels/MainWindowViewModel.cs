using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using VeKit.Models;
using VeKit.Services;
using ThemeMode = VeKit.Services.ThemeMode;

namespace VeKit.ViewModels
{
    public sealed class NavItem
    {
        public string Name { get; init; } = "";
        public string Tag { get; init; } = "";
        public string IconResourceKey { get; init; } = "";
        public Geometry? IconGeometry { get; init; }
    }

    public sealed partial class MainWindowViewModel : ObservableObject
    {
        private readonly ISettingsService _settingsService;
        private readonly IAppLifecycleService _appLifecycleService;
        private readonly HomePageViewModel _homePageViewModel;
        private readonly IThemeService _themeService;
        private readonly ILogService _logService;
        private readonly IDialogService _dialogService;
        private readonly ILogger<MainWindowViewModel> _logger;

        private bool _startupChecked;

        public IAppStatusStore Status { get; }
        public string AppVersionText { get; }
        public bool MinimizeToTray { get; private set; }
        public bool IsShuttingDown => _appLifecycleService.IsShuttingDown;
        public bool IsRunningTasks => _homePageViewModel.IsRunningTasks;

        public IReadOnlyList<NavItem> NavItems { get; }

        [ObservableProperty]
        private NavItem? _selectedNavItem;

        public MainWindowViewModel(
            ISettingsService settingsService,
            IAppLifecycleService appLifecycleService,
            HomePageViewModel homePageViewModel,
            IAppStatusStore appStatus,
            IThemeService themeService,
            ILogService logService,
            IDialogService dialogService,
            ILogger<MainWindowViewModel> logger)
        {
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            _appLifecycleService = appLifecycleService ?? throw new ArgumentNullException(nameof(appLifecycleService));
            _homePageViewModel = homePageViewModel ?? throw new ArgumentNullException(nameof(homePageViewModel));
            Status = appStatus ?? throw new ArgumentNullException(nameof(appStatus));
            _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            AppVersionText = ResolveAppVersionText();
            NavItems =
            [
                new()
                {
                    Name = "主页",
                    Tag = "Home",
                    IconResourceKey = "VeKit.Icon.Home",
                    IconGeometry = TryFindIcon("VeKit.Icon.Home"),
                },
                new()
                {
                    Name = "阿超钓鱼",
                    Tag = "Fishing",
                    IconResourceKey = "VeKit.Icon.Fishing",
                    IconGeometry = TryFindIcon("VeKit.Icon.Fishing"),
                },
                new()
                {
                    Name = "设置",
                    Tag = "Settings",
                    IconResourceKey = "VeKit.Icon.Settings",
                    IconGeometry = TryFindIcon("VeKit.Icon.Settings"),
                },
                new()
                {
                    Name = "帮助",
                    Tag = "Help",
                    IconResourceKey = "VeKit.Icon.Help",
                    IconGeometry = TryFindIcon("VeKit.Icon.Help"),
                },
            ];

            _selectedNavItem = NavItems[0];
            _settingsService.SettingsChanged += OnSettingsChanged;
        }

        public void InitializeStartupSettings()
        {
            try
            {
                var savedSettings = _settingsService.Load();
                var savedTheme = savedSettings?.Theme ?? "System";
                MinimizeToTray = savedSettings?.MinimizeToTray == true;
                _logService.DebugLogEnabled = savedSettings?.ShowDebugLogs == true;
                _themeService.Apply(_themeService.Parse(savedTheme));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取程序设置失败，已回退至默认主题");
                _dialogService.ShowWarning(
                    $"读取程序设置失败，已使用默认主题。\n\n{ex.Message}",
                    "设置读取失败");
                MinimizeToTray = false;
                _logService.DebugLogEnabled = AppConstants.DebugLogEnabled;
                _themeService.Apply(ThemeMode.System);
            }
        }

        public void HandleWindowLoaded(string? startupNotice)
        {
            if (_startupChecked) return;
            _startupChecked = true;

            if (!string.IsNullOrEmpty(startupNotice))
                _dialogService.ShowInfo(startupNotice, "VeKit 数据初始化");

            bool hasAcceptedAgreement;
            try
            {
                hasAcceptedAgreement = _settingsService.HasAcceptedAgreement();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "读取协议确认状态失败");
                _dialogService.ShowError(
                    $"读取协议确认状态失败：{ex.Message}",
                    "设置读取失败");
                _ = _appLifecycleService.RequestShutdownAsync(exitCode: -1, confirmIfRunningTasks: false);
                return;
            }

            if (hasAcceptedAgreement) return;

            var accepted = _dialogService.ShowAgreementDialog();
            if (!accepted)
            {
                _ = _appLifecycleService.RequestShutdownAsync(exitCode: 0, confirmIfRunningTasks: false);
                return;
            }

            try
            {
                _settingsService.MarkAgreementAccepted();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "保存协议确认状态失败");
                _dialogService.ShowError(
                    $"保存协议确认状态失败：{ex.Message}",
                    "设置保存失败");
                _ = _appLifecycleService.RequestShutdownAsync(exitCode: -1, confirmIfRunningTasks: false);
            }
        }

        public Task<bool> RequestShutdownAsync()
            => _appLifecycleService.RequestShutdownAsync(
                exitCode: 0,
                confirmIfRunningTasks: true,
                shutdownTimeout: TimeSpan.FromSeconds(5));

        public void Cleanup()
        {
            _settingsService.SettingsChanged -= OnSettingsChanged;
        }

        private void OnSettingsChanged(UserSettings settings)
        {
            MinimizeToTray = settings.MinimizeToTray;
            _logService.DebugLogEnabled = settings.ShowDebugLogs;
        }

        private static string ResolveAppVersionText()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVersion))
            {
                var plusIndex = infoVersion.IndexOf('+');
                var cleanVersion = plusIndex > 0 ? infoVersion[..plusIndex] : infoVersion;
                return cleanVersion.StartsWith('v') ? cleanVersion : $"v{cleanVersion}";
            }

            var version = assembly.GetName().Version;
            return version is null ? "v1.0.0" : $"v{version.ToString(3)}";
        }

        private static Geometry? TryFindIcon(string resourceKey)
            => Application.Current?.TryFindResource(resourceKey) as Geometry;
    }
}
