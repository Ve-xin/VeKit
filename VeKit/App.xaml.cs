using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using VeKit.Controls;
using VeKit.Pages;
using VeKit.Services;
using VeKit.Services.Fishing;
using VeKit.ViewModels;
using AppLogLevel = VeKit.Models.LogLevel;

namespace VeKit;

public partial class App : Application
{
    private static readonly object CrashLogSync = new();
    private static readonly TimeSpan UiExceptionBurstWindow = TimeSpan.FromSeconds(10);
    private const int UiExceptionBurstThreshold = 3;
    private const string SingleInstanceMutexName = @"Local\VeKit.SingleInstance.Mutex";
    private const string SingleInstanceActivateEventName = @"Local\VeKit.SingleInstance.ActivateEvent";

    private readonly object _uiExceptionWindowSync = new();
    private readonly Queue<DateTimeOffset> _recentUiExceptionTimestamps = new();
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateInstanceEvent;
    private CancellationTokenSource? _activateListenerCts;
    private bool _ownsSingleInstanceMutex;
    private IPathProvider? _pathProvider;
    private Logger? _serilogLogger;
    private ServiceProvider? _serviceProvider;
    private int _handlingUiException;
    private int _exitingOnFatalError;
    private string? _startupNotice;

    protected override void OnStartup(StartupEventArgs e)
    {
        RegisterGlobalExceptionHandlers();

        base.OnStartup(e);

        try
        {
            if (!TryAcquireSingleInstance())
            {
                SignalExistingInstance();
                Shutdown(0);
                return;
            }

            var pathProvider = new VeKitPathProvider();
            _pathProvider = pathProvider;

            var migrationNotices = pathProvider.InitializeStorage();

            if (migrationNotices.Count > 0)
                _startupNotice = string.Join(Environment.NewLine, migrationNotices);

            _serilogLogger = LogStorageService.CreateSharedFileLogger(pathProvider.LogsDirectory);
            Log.Logger = _serilogLogger;
            _serviceProvider = BuildServiceProvider(_serilogLogger, pathProvider);

            var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
            logger.LogInformation("VeKit 启动完成，模板目录：{BundlePath}", pathProvider.TemplateDirectory);

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            StartSingleInstanceActivationListener();
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            var logPath = WriteCrashLog("App.OnStartup", ex);
            var hint = string.IsNullOrEmpty(logPath)
                ? string.Empty
                : $"\n\n详细日志已写入：\n{logPath}";
            ShowErrorSafely(
                $"VeKit 初始化失败，程序无法继续运行。\n\n{ex.Message}{hint}",
                "启动失败");
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        string? restartExecutablePath = null;
        try
        {
            restartExecutablePath = _serviceProvider?
                .GetService<IAppLifecycleService>()?
                .ConsumePendingRestartExecutablePath();

            UnregisterGlobalExceptionHandlers();
            _serviceProvider?.Dispose();
            _serviceProvider = null;

            _serilogLogger?.Dispose();
            _serilogLogger = null;
            Log.CloseAndFlush();

            ReleaseSingleInstance();
        }
        finally
        {
            base.OnExit(e);
        }

        if (!string.IsNullOrWhiteSpace(restartExecutablePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(restartExecutablePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                try
                {
                    MessageBox.Show(
                        $"程序已退出，但自动重启失败，请手动重新启动。\n\n{ex.Message}",
                        "重启失败",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                catch
                {
                }
            }
        }
    }

    private static ServiceProvider BuildServiceProvider(Logger serilogLogger, IPathProvider pathProvider)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
            builder.AddSerilog(serilogLogger, dispose: false);
        });

        services.AddSingleton<Serilog.ILogger>(serilogLogger);
        services.AddSingleton(pathProvider);
        services.AddSingleton<IAppStatusStore, AppStatus>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IDispatcherService, WpfDispatcherService>();
        services.AddSingleton<ISettingsService, JsonSettingsService>();
        services.AddSingleton<ILogStorageService>(sp =>
            new LogStorageService(
                sp.GetRequiredService<Serilog.ILogger>(),
                sp.GetRequiredService<IPathProvider>().LogsDirectory));
        services.AddSingleton<ILogService, LogService>();
        services.AddSingleton<IDeviceService, DeviceService>();
        services.AddSingleton<IMaaTaskSessionFactory, MaaTaskSessionFactory>();
        services.AddSingleton<IFishingBotService, FishingBotService>();
        services.AddSingleton<ITaskBatchRunner, TaskBatchRunner>();
        services.AddSingleton<IDiagnosticBundleService, DiagnosticBundleService>();
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        services.AddSingleton<IShellService, WindowsShellService>();
        services.AddSingleton<IPageProvider>(sp => new DiPageProvider(
            () => sp.GetRequiredService<HomePage>(),
            () => sp.GetRequiredService<FishingPage>(),
            () => sp.GetRequiredService<SettingsPage>(),
            () => sp.GetRequiredService<HelpPage>()));

        services.AddSingleton<HomePageViewModel>();
        services.AddSingleton<FishingPageViewModel>();
        services.AddSingleton<IAppLifecycleService, AppLifecycleService>();
        services.AddSingleton<SettingsPageViewModel>();
        services.AddSingleton<HelpPageViewModel>();
        services.AddSingleton<MainWindowViewModel>();

        services.AddSingleton<HomePage>();
        services.AddSingleton<FishingPage>();
        services.AddSingleton<SettingsPage>();
        services.AddSingleton<HelpPage>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
    }

    public string? ConsumeStartupNotice()
    {
        var notice = _startupNotice;
        _startupNotice = null;
        return notice;
    }

    private bool TryAcquireSingleInstance()
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: false, SingleInstanceMutexName);
            var acquired = false;
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromMilliseconds(350));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
            {
                mutex.Dispose();
                return false;
            }

            _singleInstanceMutex = mutex;
            _ownsSingleInstanceMutex = true;
            _activateInstanceEvent = new EventWaitHandle(
                initialState: false,
                EventResetMode.AutoReset,
                SingleInstanceActivateEventName);
            return true;
        }
        catch
        {
            return true;
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var activateEvent = EventWaitHandle.OpenExisting(SingleInstanceActivateEventName);
            activateEvent.Set();
        }
        catch
        {
        }
    }

    private void StartSingleInstanceActivationListener()
    {
        var activateEvent = _activateInstanceEvent;
        if (activateEvent is null)
            return;

        var cts = new CancellationTokenSource();
        _activateListenerCts = cts;
        var waitHandles = new WaitHandle[] { activateEvent, cts.Token.WaitHandle };

        _ = Task.Run(() =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var signaledIndex = WaitHandle.WaitAny(waitHandles);
                    if (signaledIndex != 0 || cts.IsCancellationRequested)
                        break;

                    var dispatcher = Dispatcher;
                    if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                        break;

                    dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        if (MainWindow is MainWindow mainWindow)
                            mainWindow.RestoreAndActivate();
                    }));
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Log.ForContext<App>().Debug(ex, "单实例唤醒监听线程异常退出");
            }
        });
    }

    private void ReleaseSingleInstance()
    {
        var cts = Interlocked.Exchange(ref _activateListenerCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
        }

        var activateEvent = Interlocked.Exchange(ref _activateInstanceEvent, null);
        activateEvent?.Dispose();

        var mutex = Interlocked.Exchange(ref _singleInstanceMutex, null);
        if (mutex is not null)
        {
            if (_ownsSingleInstanceMutex)
            {
                _ownsSingleInstanceMutex = false;
                try { mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
            }
            mutex.Dispose();
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void UnregisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var isFatal = IsFatalException(e.Exception);
        var isBurstStorm = !isFatal && RecordUiExceptionAndCheckStorm();
        var shouldTerminate = isFatal || isBurstStorm;

        var source = isFatal
            ? "DispatcherUnhandledException (Fatal)"
            : isBurstStorm
                ? "DispatcherUnhandledException (BurstCircuitBreaker)"
                : "DispatcherUnhandledException";

        var logPath = WriteCrashLog(source, e.Exception);
        e.Handled = true;

        var locationHint = string.IsNullOrEmpty(logPath)
            ? "请在「设置 → 日志与数据路径」中打开日志目录并导出日志文件反馈给开发者。"
            : $"错误详情已记录到以下日志文件：\n{logPath}\n\n您也可以在「设置 → 日志与数据路径」中打开日志目录导出并反馈。";

        if (shouldTerminate)
        {
            if (Interlocked.CompareExchange(ref _exitingOnFatalError, 1, 0) != 0)
                return;

            try
            {
                var reasonText = isFatal
                    ? $"程序发生不可恢复的严重异常（{e.Exception.GetType().Name}），为避免状态损坏，程序即将退出。"
                    : $"程序在 {UiExceptionBurstWindow.TotalSeconds:0} 秒内连续发生多次未处理异常，界面状态可能已损坏，程序即将退出。";

                ShowErrorSafely(
                    $"{reasonText}\n\n错误信息：{e.Exception.Message}\n\n{locationHint}",
                    "严重异常");
            }
            finally
            {
                Shutdown(-1);
            }
            return;
        }

        if (Volatile.Read(ref _exitingOnFatalError) != 0)
            return;

        if (Interlocked.CompareExchange(ref _handlingUiException, 1, 0) != 0)
            return;

        try
        {
            ShowErrorSafely(
                $"程序运行过程中发生未处理的异常。\n\n错误信息：{e.Exception.Message}\n\n{locationHint}",
                "程序异常");
        }
        finally
        {
            Interlocked.Exchange(ref _handlingUiException, 0);
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var source = $"AppDomain.UnhandledException (IsTerminating={e.IsTerminating})";
        if (e.ExceptionObject is Exception ex)
            WriteCrashLog(source, ex);
        else
            WriteCrashLog(source, e.ExceptionObject?.ToString() ?? "<null>");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        var isFatal = IsFatalException(e.Exception);
        var source = isFatal
            ? "TaskScheduler.UnobservedTaskException (Fatal)"
            : "TaskScheduler.UnobservedTaskException";

        var logPath = WriteCrashLog(source, e.Exception);
        e.SetObserved();

        TryLogToConsole($"后台任务发生未观察异常：{e.Exception.GetBaseException().Message}", e.Exception);

        if (!isFatal || Interlocked.CompareExchange(ref _exitingOnFatalError, 1, 0) != 0)
            return;

        var dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
        {
            try
            {
                var locationHint = string.IsNullOrEmpty(logPath)
                    ? "请导出诊断日志反馈给开发者。"
                    : $"错误详情已记录到：\n{logPath}";
                ShowErrorSafely(
                    $"后台任务发生不可恢复的严重异常，程序即将退出。\n\n错误信息：{e.Exception.GetBaseException().Message}\n\n{locationHint}",
                    "严重异常");
            }
            finally
            {
                Shutdown(-1);
            }
        }));
    }

    private bool RecordUiExceptionAndCheckStorm()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_uiExceptionWindowSync)
        {
            while (_recentUiExceptionTimestamps.Count > 0
                && now - _recentUiExceptionTimestamps.Peek() > UiExceptionBurstWindow)
            {
                _recentUiExceptionTimestamps.Dequeue();
            }

            _recentUiExceptionTimestamps.Enqueue(now);
            return _recentUiExceptionTimestamps.Count >= UiExceptionBurstThreshold;
        }
    }

    private static bool IsFatalException(Exception exception)
    {
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<Exception>();
        stack.Push(exception);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current))
                continue;

            if (current is OutOfMemoryException
                or AccessViolationException
                or StackOverflowException
                or InsufficientExecutionStackException
                or BadImageFormatException
                or SEHException
                or XamlParseException
                or TypeInitializationException)
            {
                return true;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                    stack.Push(inner);
            }
            else if (current.InnerException is not null)
            {
                stack.Push(current.InnerException);
            }
        }

        return false;
    }

    private void TryLogToConsole(string message, Exception exception)
    {
        try
        {
            var logService = _serviceProvider?.GetService<ILogService>();
            logService?.Log(message, AppLogLevel.Error, exception: exception, source: nameof(App));
        }
        catch
        {
        }
    }

    private string? WriteCrashLog(string source, Exception exception)
    {
        try
        {
            Log.ForContext("SourceContext", source).Fatal(exception, "捕获未处理异常");
        }
        catch
        {
        }

        return WriteCrashLog(source, exception.ToString());
    }

    private string? WriteCrashLog(string source, string exceptionDetails)
    {
        try
        {
            var logsDirectory = ResolveLogsDirectory();
            Directory.CreateDirectory(logsDirectory);

            var filePath = Path.Combine(logsDirectory, $"crash-{DateTime.Now:yyyyMMdd}.log");
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
            var thread = Thread.CurrentThread;

            var sb = new StringBuilder();
            sb.AppendLine("========================================================================");
            sb.AppendLine($"Time      : {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"Source    : {source}");
            sb.AppendLine($"Version   : {version}");
            sb.AppendLine($"Runtime   : {Environment.Version}");
            sb.AppendLine($"OS        : {Environment.OSVersion}");
            sb.AppendLine($"Thread    : #{thread.ManagedThreadId} ({thread.Name ?? "unnamed"})");
            sb.AppendLine("Exception :");
            sb.AppendLine(exceptionDetails);
            sb.AppendLine();

            lock (CrashLogSync)
            {
                File.AppendAllText(filePath, sb.ToString(), Encoding.UTF8);
            }

            return filePath;
        }
        catch
        {
            return null;
        }
    }

    private string ResolveLogsDirectory()
    {
        try
        {
            return _pathProvider?.LogsDirectory ?? VeKitPaths.LogsDirectory;
        }
        catch
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "VeKit", "Logs");
        }
    }

    private static void ShowErrorSafely(string message, string title)
    {
        try
        {
            AppDialog.ShowError(message, title);
        }
        catch
        {
            try
            {
                MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
            }
        }
    }
}
