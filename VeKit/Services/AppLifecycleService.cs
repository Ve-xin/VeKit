using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.Logging;
using VeKit.ViewModels;

namespace VeKit.Services
{
    public sealed class AppLifecycleService : IAppLifecycleService
    {
        private static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(5);

        private readonly HomePageViewModel _homePageViewModel;
        private readonly IAppStatusStore _appStatus;
        private readonly IDialogService _dialogService;
        private readonly ILogger<AppLifecycleService> _logger;
        private int _isConfirming;
        private int _isShuttingDown;
        private string? _pendingRestartExecutablePath;

        public bool IsShuttingDown => Volatile.Read(ref _isShuttingDown) != 0;

        public AppLifecycleService(
            HomePageViewModel homePageViewModel,
            IAppStatusStore appStatus,
            IDialogService dialogService,
            ILogger<AppLifecycleService> logger)
        {
            _homePageViewModel = homePageViewModel ?? throw new ArgumentNullException(nameof(homePageViewModel));
            _appStatus = appStatus ?? throw new ArgumentNullException(nameof(appStatus));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task<bool> RequestShutdownAsync(
            int exitCode = 0,
            bool confirmIfRunningTasks = true,
            TimeSpan? shutdownTimeout = null)
        {
            return ShutdownCoreAsync(
                exitCode,
                confirmIfRunningTasks,
                restartExecutablePath: null,
                shutdownTimeout ?? DefaultShutdownTimeout);
        }

        public Task<bool> RequestRestartAsync(
            bool confirmIfRunningTasks = true,
            TimeSpan? shutdownTimeout = null)
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                throw new InvalidOperationException("无法获取有效的当前程序路径。");

            return ShutdownCoreAsync(
                exitCode: 0,
                confirmIfRunningTasks,
                restartExecutablePath: executablePath,
                shutdownTimeout ?? DefaultShutdownTimeout);
        }

        public string? ConsumePendingRestartExecutablePath()
            => Interlocked.Exchange(ref _pendingRestartExecutablePath, null);

        private async Task<bool> ShutdownCoreAsync(
            int exitCode,
            bool confirmIfRunningTasks,
            string? restartExecutablePath,
            TimeSpan shutdownTimeout)
        {
            if (IsShuttingDown)
                return true;

            var isRestart = !string.IsNullOrWhiteSpace(restartExecutablePath);
            var isRunningTasks = _homePageViewModel.IsRunningTasks;

            if (confirmIfRunningTasks && isRunningTasks)
            {
                if (Interlocked.CompareExchange(ref _isConfirming, 1, 0) != 0)
                    return false;

                bool confirmed;
                try
                {
                    confirmed = isRestart
                        ? _dialogService.Confirm(
                            "当前有自动化任务正在执行，重启程序将先停止任务并释放设备连接。确定要重启吗？",
                            "重启确认",
                            okText: "停止并重启",
                            cancelText: "继续运行")
                        : _dialogService.Confirm(
                            "当前有自动化任务正在执行，关闭窗口将先停止任务并释放设备连接。确定要退出吗？",
                            "退出确认",
                            okText: "停止并退出",
                            cancelText: "继续运行");
                }
                finally
                {
                    Interlocked.Exchange(ref _isConfirming, 0);
                }

                if (!confirmed)
                    return false;
            }

            if (Interlocked.CompareExchange(ref _isShuttingDown, 1, 0) != 0)
                return true;

            if (isRestart)
                Interlocked.Exchange(ref _pendingRestartExecutablePath, restartExecutablePath);

            var mainWindow = Application.Current?.MainWindow;
            if (isRunningTasks && mainWindow is not null)
            {
                mainWindow.Title = isRestart ? "VeKit - 正在停止任务并重启…" : "VeKit - 正在停止任务…";
                _appStatus.TaskStatusText = "任务状态：正在停止任务…";
                mainWindow.IsEnabled = false;
            }

            try
            {
                await _homePageViewModel.CleanupAsync(shutdownTimeout);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, isRestart ? "重启程序清理资源时发生异常" : "关闭程序清理资源时发生异常");
            }
            finally
            {
                Application.Current?.Shutdown(exitCode);
            }

            return true;
        }
    }
}
