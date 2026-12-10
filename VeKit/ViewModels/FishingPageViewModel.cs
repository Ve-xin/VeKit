using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VeKit.Models;
using VeKit.Services;
using AppLogLevel = VeKit.Models.LogLevel;

namespace VeKit.ViewModels
{
    public sealed partial class FishingPageViewModel : ObservableObject, IDisposable
    {
        private readonly HomePageViewModel _homePageViewModel;
        private readonly ISettingsService _settingsService;
        private readonly ILogService _logService;
        private readonly IDialogService _dialogService;
        private readonly ILogger<FishingPageViewModel> _logger;
        private bool _disposed;

        public ObservableCollection<LogEntry> VisibleLogs => _logService.VisibleLogs;
        public string TargetDeviceText => _homePageViewModel.TargetDeviceText;
        public bool IsRunningTasks => _homePageViewModel.IsRunningTasks;
        public string StatusSummary => _homePageViewModel.IsRunningTasks
            ? _homePageViewModel.StatusText
            : _homePageViewModel.ConnectedDeviceCount > 0
                ? "设备已连接 · 可随时开始钓鱼"
                : "尚未连接设备 · 请先在「主页」扫描并连接模拟器";

        [ObservableProperty] private string _configStatusText = string.Empty;

        // Timing
        [ObservableProperty] private string _targetCyclesText = "10";
        [ObservableProperty] private string _castToLiftMsText = "6200";
        [ObservableProperty] private string _liftToHoldMsText = "800";
        [ObservableProperty] private string _holdMsText = "2000";
        [ObservableProperty] private string _adjustEveryMsText = "250";
        [ObservableProperty] private string _castVerifyMsText = "1200";
        [ObservableProperty] private string _settleTimeoutSecondsText = "30";

        // Frequency
        [ObservableProperty] private string _swingPeriodMsText = "300";
        [ObservableProperty] private string _reelSwipeMsText = "450";
        [ObservableProperty] private string _clickPerSecText = "3.2";
        [ObservableProperty] private string _clickMsText = "50";
        [ObservableProperty] private string _swingMsText = "80";
        [ObservableProperty] private string _swingDxText = "150";

        // Compensation & Bar & Thresholds
        [ObservableProperty] private bool _compEnabled = true;
        [ObservableProperty] private string _highPxText = "1025";
        [ObservableProperty] private string _lowPxText = "950";
        [ObservableProperty] private string _pauseSecondsText = "0.6";
        [ObservableProperty] private string _pauseCooldownSecondsText = "0.8";
        [ObservableProperty] private string _boostCpsText = "4.5";
        [ObservableProperty] private string _boostSecondsText = "1.0";
        [ObservableProperty] private string _thrLineText = "970";
        [ObservableProperty] private string _safeMaxText = "1085";
        [ObservableProperty] private string _templateThresholdText = "0.72";
        [ObservableProperty] private string _panelCreamThresholdText = "0.18";

        // Taps & Swipes (1600x900 reference space)
        [ObservableProperty] private string _liftPointText = "1320,722";
        [ObservableProperty] private string _reelPointText = "1356,700";
        [ObservableProperty] private string _againPointText = "1130,754";
        [ObservableProperty] private string _castTapPointText = "1350,679";
        [ObservableProperty] private string _baitIconPointText = "1103,740";
        [ObservableProperty] private string _swingCenterPointText = "297,661";
        [ObservableProperty] private string _castSwipeText = "1344,760,1344,360,260";
        [ObservableProperty] private string _reelSwipeText = "1356,720,1356,650,50";

        public FishingPageViewModel(
            HomePageViewModel homePageViewModel,
            ISettingsService settingsService,
            ILogService logService,
            IDialogService dialogService,
            ILogger<FishingPageViewModel> logger)
        {
            _homePageViewModel = homePageViewModel ?? throw new ArgumentNullException(nameof(homePageViewModel));
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            _homePageViewModel.PropertyChanged += OnHomePropertyChanged;
            LoadFromSettings();
        }

        private void OnHomePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(HomePageViewModel.TargetDeviceText)
                or nameof(HomePageViewModel.ConnectedDeviceCount)
                or nameof(HomePageViewModel.IsRunningTasks)
                or nameof(HomePageViewModel.IsScanning)
                or nameof(HomePageViewModel.StatusText))
            {
                OnPropertyChanged(nameof(TargetDeviceText));
                OnPropertyChanged(nameof(IsRunningTasks));
                OnPropertyChanged(nameof(StatusSummary));
                StartFishingCommand.NotifyCanExecuteChanged();
                StopFishingCommand.NotifyCanExecuteChanged();
            }
        }

        private bool CanStartFishing() => _homePageViewModel.CanRunFishingTask();
        private bool CanStopFishing() => _homePageViewModel.IsRunningTasks;

        [RelayCommand(CanExecute = nameof(CanStartFishing))]
        private async Task StartFishingAsync()
        {
            if (!SaveCore(silent: true))
                return;

            await _homePageViewModel.RunFishingTaskAsync();
        }

        [RelayCommand(CanExecute = nameof(CanStopFishing))]
        private void StopFishing() => _homePageViewModel.RequestStopTasks();

        [RelayCommand]
        private void SaveSettings() => SaveCore(silent: false);

        [RelayCommand]
        private void ResetDefaults()
        {
            if (!_dialogService.Confirm(
                    "确定将全部钓鱼参数恢复为默认值吗？",
                    "恢复默认参数",
                    okText: "恢复默认",
                    cancelText: "取消"))
            {
                return;
            }

            ApplyToFields(FishingSettings.CreateDefault());
            SaveCore(silent: false);
        }

        [RelayCommand]
        private void ClearLog() => _logService.Clear();

        private void LoadFromSettings()
        {
            try
            {
                var cfg = _settingsService.Load()?.Fishing ?? FishingSettings.CreateDefault();
                ApplyToFields(cfg.Normalize());
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取钓鱼参数失败，已回退默认参数");
                ApplyToFields(FishingSettings.CreateDefault());
            }
        }

        private void ApplyToFields(FishingSettings cfg)
        {
            TargetCyclesText = cfg.TargetCycles.ToString(CultureInfo.InvariantCulture);
            CastToLiftMsText = cfg.CastToLiftMs.ToString(CultureInfo.InvariantCulture);
            LiftToHoldMsText = cfg.LiftToHoldMs.ToString(CultureInfo.InvariantCulture);
            HoldMsText = cfg.HoldMs.ToString(CultureInfo.InvariantCulture);
            AdjustEveryMsText = cfg.AdjustEveryMs.ToString(CultureInfo.InvariantCulture);
            CastVerifyMsText = cfg.CastVerifyMs.ToString(CultureInfo.InvariantCulture);
            SettleTimeoutSecondsText = cfg.SettleTimeoutSeconds.ToString("0.##", CultureInfo.InvariantCulture);

            SwingPeriodMsText = cfg.SwingPeriodMs.ToString(CultureInfo.InvariantCulture);
            ReelSwipeMsText = cfg.ReelSwipeMs.ToString(CultureInfo.InvariantCulture);
            ClickPerSecText = cfg.ClickPerSec.ToString("0.##", CultureInfo.InvariantCulture);
            ClickMsText = cfg.ClickMs.ToString(CultureInfo.InvariantCulture);
            SwingMsText = cfg.SwingMs.ToString(CultureInfo.InvariantCulture);
            SwingDxText = cfg.SwingDx.ToString(CultureInfo.InvariantCulture);

            CompEnabled = cfg.CompEnabled;
            HighPxText = cfg.HighPx.ToString(CultureInfo.InvariantCulture);
            LowPxText = cfg.LowPx.ToString(CultureInfo.InvariantCulture);
            PauseSecondsText = cfg.PauseSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            PauseCooldownSecondsText = cfg.PauseCooldownSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            BoostCpsText = cfg.BoostCps.ToString("0.##", CultureInfo.InvariantCulture);
            BoostSecondsText = cfg.BoostSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            ThrLineText = cfg.ThrLine.ToString(CultureInfo.InvariantCulture);
            SafeMaxText = cfg.SafeMax.ToString(CultureInfo.InvariantCulture);
            TemplateThresholdText = cfg.TemplateThreshold.ToString("0.##", CultureInfo.InvariantCulture);
            PanelCreamThresholdText = cfg.PanelCreamThreshold.ToString("0.##", CultureInfo.InvariantCulture);

            LiftPointText = cfg.LiftPoint.ToString();
            ReelPointText = cfg.ReelPoint.ToString();
            AgainPointText = cfg.AgainPoint.ToString();
            CastTapPointText = cfg.CastTapPoint.ToString();
            BaitIconPointText = cfg.BaitIconPoint.ToString();
            SwingCenterPointText = cfg.SwingCenterPoint.ToString();
            CastSwipeText = cfg.CastSwipe.ToString();
            ReelSwipeText = cfg.ReelSwipe.ToString();
        }

        private bool SaveCore(bool silent)
        {
            var defaults = FishingSettings.CreateDefault();
            var badFields = new List<string>();
            var parsed = new FishingSettings
            {
                TargetCycles = ParseInt(TargetCyclesText, defaults.TargetCycles, "目标轮次", badFields),
                CastToLiftMs = ParseInt(CastToLiftMsText, defaults.CastToLiftMs, "抛竿→提竿", badFields),
                LiftToHoldMs = ParseInt(LiftToHoldMsText, defaults.LiftToHoldMs, "提竿→长按", badFields),
                HoldMs = ParseInt(HoldMsText, defaults.HoldMs, "开局长按收线", badFields),
                AdjustEveryMs = ParseInt(AdjustEveryMsText, defaults.AdjustEveryMs, "读图微调间隔", badFields),
                CastVerifyMs = ParseInt(CastVerifyMsText, defaults.CastVerifyMs, "抛竿校验等待", badFields),
                SettleTimeoutSeconds = ParseDouble(SettleTimeoutSecondsText, defaults.SettleTimeoutSeconds, "等结算超时", badFields),

                SwingPeriodMs = ParseInt(SwingPeriodMsText, defaults.SwingPeriodMs, "摆杆间隔", badFields),
                ReelSwipeMs = ParseInt(ReelSwipeMsText, defaults.ReelSwipeMs, "收线上滑间隔", badFields),
                ClickPerSec = ParseDouble(ClickPerSecText, defaults.ClickPerSec, "主力点击频率", badFields),
                ClickMs = ParseInt(ClickMsText, defaults.ClickMs, "单次点击时长", badFields),
                SwingMs = ParseInt(SwingMsText, defaults.SwingMs, "摆杆滑动时长", badFields),
                SwingDx = ParseInt(SwingDxText, defaults.SwingDx, "摆杆左右幅度", badFields),

                CompEnabled = CompEnabled,
                HighPx = ParseInt(HighPxText, defaults.HighPx, "偏高阈值", badFields),
                LowPx = ParseInt(LowPxText, defaults.LowPx, "偏低阈值", badFields),
                PauseSeconds = ParseDouble(PauseSecondsText, defaults.PauseSeconds, "降压停手时长", badFields),
                PauseCooldownSeconds = ParseDouble(PauseCooldownSecondsText, defaults.PauseCooldownSeconds, "降压冷却", badFields),
                BoostCps = ParseDouble(BoostCpsText, defaults.BoostCps, "增压频率", badFields),
                BoostSeconds = ParseDouble(BoostSecondsText, defaults.BoostSeconds, "增压时长", badFields),
                ThrLine = ParseInt(ThrLineText, defaults.ThrLine, "阈值竖线", badFields),
                SafeMax = ParseInt(SafeMaxText, defaults.SafeMax, "安全上限", badFields),
                TemplateThreshold = ParseDouble(TemplateThresholdText, defaults.TemplateThreshold, "模板匹配阈值", badFields),
                PanelCreamThreshold = ParseDouble(PanelCreamThresholdText, defaults.PanelCreamThreshold, "鱼饵面板阈值", badFields),

                LiftPoint = ParsePoint(LiftPointText, defaults.LiftPoint, "提竿坐标", badFields),
                ReelPoint = ParsePoint(ReelPointText, defaults.ReelPoint, "收线坐标", badFields),
                AgainPoint = ParsePoint(AgainPointText, defaults.AgainPoint, "再钓一次坐标", badFields),
                CastTapPoint = ParsePoint(CastTapPointText, defaults.CastTapPoint, "点击抛竿坐标", badFields),
                BaitIconPoint = ParsePoint(BaitIconPointText, defaults.BaitIconPoint, "鱼饵图标坐标", badFields),
                SwingCenterPoint = ParsePoint(SwingCenterPointText, defaults.SwingCenterPoint, "摆杆中心坐标", badFields),
                CastSwipe = ParseSwipe(CastSwipeText, defaults.CastSwipe, "抛竿上滑轨迹", badFields),
                ReelSwipe = ParseSwipe(ReelSwipeText, defaults.ReelSwipe, "收线上滑轨迹", badFields),
            }.Normalize();

            ApplyToFields(parsed);

            try
            {
                var userSettings = _settingsService.Load() ?? UserSettings.CreateDefault();
                userSettings.Fishing = parsed;
                _settingsService.Save(userSettings);

                var msg = badFields.Count > 0
                    ? $"已保存 {DateTime.Now:HH:mm:ss}（{badFields.Count} 项格式有误，已回退默认：{string.Join("、", badFields)}）"
                    : $"已保存 {DateTime.Now:HH:mm:ss}";
                ConfigStatusText = msg;

                if (!silent || badFields.Count > 0)
                    _logService.Log($"[钓鱼配置] {msg}", badFields.Count > 0 ? AppLogLevel.Warning : AppLogLevel.Success, source: nameof(FishingPageViewModel));
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "保存钓鱼参数失败");
                ConfigStatusText = $"保存失败：{ex.Message}";
                _logService.Log($"[钓鱼配置] 保存失败：{ex.Message}", AppLogLevel.Error, exception: ex, source: nameof(FishingPageViewModel));
                return false;
            }
        }

        private static int ParseInt(string? text, int fallback, string label, List<string> bad)
        {
            if (double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                return (int)Math.Round(val);
            bad.Add(label);
            return fallback;
        }

        private static double ParseDouble(string? text, double fallback, string label, List<string> bad)
        {
            if (double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                return val;
            bad.Add(label);
            return fallback;
        }

        private static FishingPoint ParsePoint(string? text, FishingPoint fallback, string label, List<string> bad)
        {
            if (FishingPoint.TryParse(text, out var pt))
                return pt;
            bad.Add(label);
            return fallback.Clone();
        }

        private static FishingSwipe ParseSwipe(string? text, FishingSwipe fallback, string label, List<string> bad)
        {
            if (FishingSwipe.TryParse(text, out var sw))
                return sw;
            bad.Add(label);
            return fallback.Clone();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _homePageViewModel.PropertyChanged -= OnHomePropertyChanged;
        }
    }
}
