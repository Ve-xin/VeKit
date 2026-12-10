using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeKit.Models;
using VeKit.Services.Fishing;

namespace VeKit.Services
{
    public sealed class TaskBatchRunner : ITaskBatchRunner
    {
        private readonly ILogService _logService;
        private readonly IDispatcherService _dispatcher;
        private readonly IMaaTaskSessionFactory _sessionFactory;
        private readonly IFishingBotService? _fishingBotService;
        private readonly object _stateSync = new();
        private readonly Stopwatch _taskStopwatch = new();
        private readonly Stopwatch _batchStopwatch = new();

        private IReadOnlyList<TaskExecution> _latestExecutions = Array.Empty<TaskExecution>();
        private CancellationTokenSource? _taskCts;
        private IMaaTaskSession? _activeService;
        private Task? _runningBatchTask;
        private TaskItem? _activeTask;
        private Guid _latestBatchExecutionId;
        private Guid? _activeExecutionId;
        private long? _activeMaaTaskId;
        private bool _isRunning;

        public bool IsRunning
        {
            get { lock (_stateSync) return _isRunning; }
        }

        public TaskItem? ActiveTask
        {
            get { lock (_stateSync) return _activeTask; }
        }

        public IReadOnlyList<TaskExecution> LatestExecutions
        {
            get { lock (_stateSync) return _latestExecutions; }
        }

        public Guid LatestBatchExecutionId
        {
            get { lock (_stateSync) return _latestBatchExecutionId; }
        }

        public TimeSpan BatchElapsed => _batchStopwatch.Elapsed;

        public event Action? StateChanged;
        public event Action<Guid>? MetricsChanged;
        public event Action<string>? StatusMessageChanged;

        public TaskBatchRunner(
            ILogService logService,
            IDispatcherService dispatcher,
            IMaaTaskSessionFactory sessionFactory,
            IFishingBotService? fishingBotService = null)
        {
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
            _fishingBotService = fishingBotService;
        }

        public Task RunBatchAsync(IDeviceController controller, string bundlePath, IReadOnlyList<TaskItem> selectedTasks)
        {
            if (controller is null) throw new ArgumentNullException(nameof(controller));
            if (string.IsNullOrWhiteSpace(bundlePath))
                throw new ArgumentException("bundlePath 不能为空", nameof(bundlePath));
            if (selectedTasks is null || selectedTasks.Count == 0)
                return Task.CompletedTask;

            bool alreadyRunning;
            lock (_stateSync)
            {
                alreadyRunning = _isRunning;
                if (!alreadyRunning)
                    _isRunning = true;
            }

            if (alreadyRunning)
            {
                _logService.Log("已有任务批次正在执行，忽略重复启动请求。", LogLevel.Warning, source: nameof(TaskBatchRunner));
                return Task.CompletedTask;
            }

            Task runTask;
            try
            {
                runTask = RunBatchCoreAsync(controller, bundlePath, selectedTasks);
            }
            catch
            {
                lock (_stateSync)
                {
                    _isRunning = false;
                }
                throw;
            }

            lock (_stateSync)
            {
                if (_isRunning)
                    _runningBatchTask = runTask;
            }

            return runTask;
        }

        public void RequestStop()
        {
            CancellationTokenSource? cts;
            lock (_stateSync)
            {
                cts = _taskCts;
            }

            if (cts is not null)
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            _logService.Log("已发送停止指令...", LogLevel.Warning);
        }

        public async Task<bool> CancelAndWaitAsync(TimeSpan? timeout = null)
        {
            CancellationTokenSource? cts;
            IMaaTaskSession? activeService;
            Task? runningTask;
            lock (_stateSync)
            {
                cts = _taskCts;
                activeService = _activeService;
                runningTask = _runningBatchTask;
            }

            if (cts is not null)
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            if (activeService is not null)
            {
                try { activeService.Abort(); }
                catch (Exception ex)
                {
                    _logService.Log($"中止底层任务服务时发生异常：{ex.Message}", LogLevel.Warning, isDebug: true, exception: ex, source: nameof(TaskBatchRunner));
                }
            }

            if (runningTask is null || runningTask.IsCompleted)
                return true;

            try
            {
                if (timeout.HasValue)
                    await runningTask.WaitAsync(timeout.Value);
                else
                    await runningTask;

                return true;
            }
            catch (TimeoutException)
            {
                _logService.Log($"等待任务停止超时（{timeout?.TotalSeconds:0.#}s），正在尝试强制释放任务资源...", LogLevel.Warning, source: nameof(TaskBatchRunner));

                if (activeService is not null)
                {
                    try
                    {
                        await Task.Run(() => activeService.Dispose()).WaitAsync(TimeSpan.FromSeconds(1));
                    }
                    catch (Exception ex)
                    {
                        _logService.Log($"超时强制释放底层任务服务失败：{ex.Message}", LogLevel.Warning, exception: ex, source: nameof(TaskBatchRunner));
                    }
                }

                return false;
            }
            catch (OperationCanceledException)
            {
                return runningTask.IsCompleted;
            }
            catch (Exception ex)
            {
                _logService.Log($"等待任务停止时发生异常：{ex.Message}", LogLevel.Error, exception: ex, source: nameof(TaskBatchRunner));
                return runningTask.IsCompleted;
            }
        }

        private async Task RunBatchCoreAsync(
            IDeviceController controller,
            string bundlePath,
            IReadOnlyList<TaskItem> selected)
        {
            var taskCts = new CancellationTokenSource();
            var ct = taskCts.Token;

            CancellationTokenSource? tickerCts = null;
            IMaaTaskSession? service = null;
            Action<string, string>? messageHandler = null;

            var batchExecutionId = Guid.NewGuid();
            var batchExecutions = new TaskExecution[selected.Count];
            for (var i = 0; i < selected.Count; i++)
            {
                var execution = new TaskExecution(Guid.NewGuid(), batchExecutionId);
                selected[i].LatestExecution = execution;
                batchExecutions[i] = execution;
            }

            lock (_stateSync)
            {
                _taskCts = taskCts;
                _latestBatchExecutionId = batchExecutionId;
                _latestExecutions = batchExecutions;
                _isRunning = true;
            }

            _batchStopwatch.Reset();
            _batchStopwatch.Start();
            NotifyStateChanged();

            tickerCts = new CancellationTokenSource();
            var tickerTask = RunElapsedTickerAsync(batchExecutionId, tickerCts.Token);

            var hasMaaTasks = selected.Any(t => !IsFishingTask(t));
            NotifyStatusMessage(hasMaaTasks ? "正在加载 Bundle..." : "正在初始化钓鱼任务...");
            _logService.Log($"准备执行 {selected.Count} 个任务，Bundle = {bundlePath}");

            try
            {
                if (hasMaaTasks)
                {
                    try
                    {
                        service = await _sessionFactory.CreateAsync(controller, bundlePath);
                        lock (_stateSync)
                        {
                            _activeService = service;
                        }
                    }
                    catch (Exception ex)
                    {
                        foreach (var execution in batchExecutions)
                        {
                            execution.SetProgressText("—");
                            execution.SetElapsedText("00:00");
                            execution.TrySetStatus(TaskRunStatus.Failed);
                        }
                        NotifyStatusMessage($"Bundle 加载失败：{ex.Message}");
                        _logService.Log($"Bundle 加载失败：{ex.Message}", LogLevel.Error, exception: ex, source: nameof(TaskBatchRunner));
                        return;
                    }

                    messageHandler = (msg, details) =>
                        _dispatcher.BeginInvoke(() => HandleMaaMessage(msg, details, batchExecutionId));
                    service.OnMessage += messageHandler;
                }

                for (var index = 0; index < selected.Count; index++)
                {
                    if (ct.IsCancellationRequested) break;

                    var task = selected[index];
                    var execution = task.LatestExecution;
                    var taskNumber = index + 1;
                    lock (_stateSync)
                    {
                        _activeTask = task;
                        _activeExecutionId = execution.ExecutionId;
                        _activeMaaTaskId = null;
                    }
                    execution.SetElapsedText("00:00");
                    execution.TrySetStatus(TaskRunStatus.Running);
                    NotifyStateChanged();

                    _taskStopwatch.Restart();

                    NotifyStatusMessage($"正在执行：{task.Name}");
                    _logService.Log($"[进度] 正在执行第 {taskNumber}/{selected.Count} 个任务：{task.Name}");
                    _logService.Log($"[状态] 第 {taskNumber}/{selected.Count} 个任务开始");
                    _logService.Log($"[MAA] 开始执行入口：{task.PipelineEntry}", isDebug: true);

                    bool ok;
                    try
                    {
                        if (IsFishingTask(task))
                        {
                            if (_fishingBotService is null)
                                throw new InvalidOperationException("钓鱼任务服务未注册。");

                            ok = await _fishingBotService.RunAsync(
                                controller,
                                bundlePath,
                                onProgress: pct => _dispatcher.BeginInvoke(() => SetProgress(execution, pct)),
                                onStatus: statusMsg => _dispatcher.BeginInvoke(() => NotifyStatusMessage(statusMsg)),
                                ct: ct);
                        }
                        else
                        {
                            ok = await service!.RunAsync(task.PipelineEntry, ct);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        ok = false;
                    }
                    finally
                    {
                        _taskStopwatch.Stop();
                        execution.SetElapsedText(_taskStopwatch.Elapsed.ToString(@"mm\:ss"));
                    }

                    if (ct.IsCancellationRequested)
                    {
                        execution.SetProgressText("—");
                        execution.TrySetStatus(TaskRunStatus.Canceled);
                    }
                    else if (ok)
                    {
                        SetProgress(execution, 100);
                        execution.TrySetStatus(TaskRunStatus.Completed);
                    }
                    else
                    {
                        execution.SetProgressText("—");
                        execution.TrySetStatus(TaskRunStatus.Failed);
                    }

                    NotifyStateChanged();
                    var result = ct.IsCancellationRequested
                        ? "已取消"
                        : ok ? "完成" : "失败";
                    _logService.Log($"[状态] 第 {taskNumber}/{selected.Count} 个任务{result}",
                        ok ? LogLevel.Success : ct.IsCancellationRequested ? LogLevel.Warning : LogLevel.Error);
                }

                if (ct.IsCancellationRequested)
                {
                    _logService.Log("任务已取消。", LogLevel.Warning);
                    NotifyStatusMessage("任务已取消");
                }
                else
                {
                    NotifyStatusMessage("任务批次结束");
                    _logService.Log("任务批次结束。", LogLevel.Success);
                }
            }
            catch (OperationCanceledException)
            {
                _logService.Log("任务已取消。", LogLevel.Warning);
                NotifyStatusMessage("任务已取消");
            }
            catch (Exception ex)
            {
                NotifyStatusMessage($"执行异常：{ex.Message}");
                _logService.Log($"执行异常：{ex.Message}", LogLevel.Error, exception: ex, source: nameof(TaskBatchRunner));
            }
            finally
            {
                if (service is not null)
                {
                    if (messageHandler is not null)
                        service.OnMessage -= messageHandler;

                    lock (_stateSync)
                    {
                        if (ReferenceEquals(_activeService, service))
                            _activeService = null;
                    }

                    var serviceToDispose = service;
                    await Task.Run(() => serviceToDispose.Dispose());
                }

                tickerCts.Cancel();
                try { await tickerTask; }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _logService.Log($"停止耗时刷新定时器时发生异常：{ex.Message}", LogLevel.Warning, isDebug: true, exception: ex, source: nameof(TaskBatchRunner));
                }
                tickerCts.Dispose();

                _batchStopwatch.Stop();

                TaskItem? activeTaskSnapshot;
                Guid? activeExecutionIdSnapshot;
                lock (_stateSync)
                {
                    activeTaskSnapshot = _activeTask;
                    activeExecutionIdSnapshot = _activeExecutionId;
                }

                if (ct.IsCancellationRequested)
                {
                    foreach (var execution in batchExecutions.Where(
                        item => item.Status is TaskRunStatus.Idle or TaskRunStatus.Running))
                    {
                        execution.SetProgressText("—");
                        execution.TrySetStatus(TaskRunStatus.Canceled);
                    }
                }
                else if (activeTaskSnapshot is { LatestExecution: var activeExecution }
                    && activeExecution.ExecutionId == activeExecutionIdSnapshot
                    && activeExecution.Status == TaskRunStatus.Running)
                {
                    activeExecution.SetProgressText("—");
                    activeExecution.TrySetStatus(TaskRunStatus.Failed);
                }

                lock (_stateSync)
                {
                    _activeTask = null;
                    _activeExecutionId = null;
                    _activeMaaTaskId = null;

                    if (ReferenceEquals(_taskCts, taskCts))
                        _taskCts = null;

                    _runningBatchTask = null;
                    _isRunning = false;
                }

                taskCts.Dispose();
                NotifyStateChanged();
            }
        }

        private async Task RunElapsedTickerAsync(Guid batchExecutionId, CancellationToken ct)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            try
            {
                while (await timer.WaitForNextTickAsync(ct))
                {
                    _dispatcher.BeginInvoke(() =>
                    {
                        Guid latestBatchId;
                        TaskItem? activeTask;
                        Guid? activeExecutionId;
                        lock (_stateSync)
                        {
                            latestBatchId = _latestBatchExecutionId;
                            activeTask = _activeTask;
                            activeExecutionId = _activeExecutionId;
                        }

                        if (batchExecutionId != latestBatchId)
                            return;

                        if (activeTask is { LatestExecution: var exec }
                            && exec.ExecutionId == activeExecutionId
                            && exec.Status == TaskRunStatus.Running)
                        {
                            exec.SetElapsedText(_taskStopwatch.Elapsed.ToString(@"mm\:ss"));
                        }

                        NotifyMetricsChanged(batchExecutionId);
                    });
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
        }

        private void HandleMaaMessage(string message, string details, Guid batchExecutionId)
        {
            var level = message.Contains("Failed", StringComparison.OrdinalIgnoreCase)
                ? LogLevel.Error
                : message.Contains("Succeeded", StringComparison.OrdinalIgnoreCase)
                    ? LogLevel.Success
                    : LogLevel.Info;
            var logMessage = string.IsNullOrWhiteSpace(details)
                ? $"[MAA] {message}"
                : $"[MAA] {message}：{details}";
            _logService.Log(logMessage, level, isDebug: true);

            Guid latestBatchId;
            TaskItem? activeTask;
            Guid? activeExecutionId;
            long? activeMaaTaskId;
            lock (_stateSync)
            {
                latestBatchId = _latestBatchExecutionId;
                activeTask = _activeTask;
                activeExecutionId = _activeExecutionId;
                activeMaaTaskId = _activeMaaTaskId;
            }

            if (batchExecutionId != latestBatchId
                || activeTask is null
                || activeExecutionId is null
                || activeTask.LatestExecution.ExecutionId != activeExecutionId
                || activeTask.LatestExecution.Status != TaskRunStatus.Running)
                return;

            if (message == "Tasker.Task.Starting")
            {
                if (!TryReadTaskDetails(details, out var taskId, out var entry))
                {
                    _logService.Log("无法读取 MAA 任务开始事件的 task_id/entry，已忽略该事件。", LogLevel.Warning);
                    return;
                }

                if (activeMaaTaskId is null && entry == activeTask.PipelineEntry)
                {
                    lock (_stateSync)
                    {
                        if (_activeMaaTaskId is null
                            && _latestBatchExecutionId == batchExecutionId
                            && _activeExecutionId == activeExecutionId)
                        {
                            _activeMaaTaskId = taskId;
                        }
                    }
                }
                return;
            }

            if (message is not ("Node.Recognition.Starting" or "Node.Recognition.Succeeded"
                or "Node.Action.Starting" or "Node.Action.Succeeded"))
                return;

            if (!TryReadTaskDetails(details, out var callbackTaskId, out _))
            {
                _logService.Log($"无法读取 MAA 进度事件的 task_id（{message}），已忽略该事件。", LogLevel.Warning);
                return;
            }

            if (callbackTaskId != activeMaaTaskId)
                return;

            var currentProgress = (int)activeTask.LatestExecution.Progress;
            switch (message)
            {
                case "Node.Recognition.Starting":
                    SetProgress(activeTask.LatestExecution, Math.Max(20, currentProgress));
                    break;
                case "Node.Recognition.Succeeded":
                    SetProgress(activeTask.LatestExecution, Math.Min(92, Math.Max(45, currentProgress + 5)));
                    break;
                case "Node.Action.Starting":
                    SetProgress(activeTask.LatestExecution, Math.Min(94, Math.Max(60, currentProgress + 3)));
                    break;
                case "Node.Action.Succeeded":
                    SetProgress(activeTask.LatestExecution, Math.Min(95, Math.Max(75, currentProgress + 5)));
                    break;
            }
        }

        private static bool TryReadTaskDetails(string details, out long taskId, out string entry)
        {
            taskId = 0;
            entry = string.Empty;

            try
            {
                using var document = JsonDocument.Parse(details);
                var root = document.RootElement;
                if (!root.TryGetProperty("task_id", out var taskIdElement)
                    || !taskIdElement.TryGetInt64(out taskId))
                    return false;

                if (root.TryGetProperty("entry", out var entryElement)
                    && entryElement.ValueKind == JsonValueKind.String)
                    entry = entryElement.GetString() ?? string.Empty;

                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private void SetProgress(TaskExecution execution, int progress)
        {
            if (!execution.TrySetProgress(progress))
                return;

            NotifyMetricsChanged(execution.BatchExecutionId);
        }

        private static bool IsFishingTask(TaskItem task)
            => string.Equals(task.PipelineEntry, AppConstants.FishingEntry, StringComparison.Ordinal);

        private void NotifyStateChanged() => StateChanged?.Invoke();
        private void NotifyMetricsChanged(Guid batchId) => MetricsChanged?.Invoke(batchId);
        private void NotifyStatusMessage(string message) => StatusMessageChanged?.Invoke(message);
    }
}
