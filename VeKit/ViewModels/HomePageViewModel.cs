using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VeKit.Models;
using VeKit.Services;

namespace VeKit.ViewModels
{
    public partial class HomePageViewModel : ObservableObject, IDisposable
    {
        private readonly IDeviceService _deviceService;
        private readonly ILogService _logService;
        private readonly ITaskBatchRunner _taskBatchRunner;
        private readonly IAppStatusStore _appStatus;
        private readonly IPathProvider _pathProvider;
        private readonly SemaphoreSlim _controllerGate = new(1, 1);
        private readonly object _cleanupSync = new();
        private readonly ConcurrentDictionary<EmulatorDevice, CancellationTokenSource> _connectCtsMap = new();

        private CancellationTokenSource? _scanCts;
        private EmulatorDevice? _activeDevice;
        private Task? _cleanupTask;
        private int _disposed;
        private bool _suppressAllSelected;

        public ObservableCollection<EmulatorDevice> Devices { get; } = new();
        public ObservableCollection<TaskItem> Tasks { get; } = new();
        public ObservableCollection<LogEntry> Logs => _logService.Logs;
        public ObservableCollection<LogEntry> VisibleLogs => _logService.VisibleLogs;

        [ObservableProperty] private string _statusText = "尚未扫描 · 点击「重新扫描」开始检测";
        [ObservableProperty] private string _overallTaskStatus = "就绪";
        [ObservableProperty] private TaskRunStatus _overallStatus = TaskRunStatus.Idle;
        [ObservableProperty] private double _overallProgress;
        [ObservableProperty] private string _overallProgressText = "0%";
        [ObservableProperty] private int _overallSuccessCount;
        [ObservableProperty] private int _overallFailureCount;
        [ObservableProperty] private string _overallElapsedText = "0.0s";
        [ObservableProperty] private bool _isScanning;
        [ObservableProperty] private bool _isAllSelected;
        [ObservableProperty] private bool _isRunningTasks;

        public int SelectedTaskCount => Tasks.Count(t => t.IsSelected);
        public int TotalTaskCount => Tasks.Count;
        public int ConnectedDeviceCount => Devices.Count(d => d.IsConnected);
        public string TargetDeviceText
        {
            get
            {
                var connected = Devices.FirstOrDefault(d => d.IsConnected);
                return connected is null
                    ? "目标设备：未连接"
                    : $"目标设备：{connected.EmulatorName}";
            }
        }

        public HomePageViewModel(
            IDeviceService deviceService,
            ILogService logService,
            ITaskBatchRunner taskBatchRunner,
            IAppStatusStore appStatus,
            IPathProvider pathProvider)
        {
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            _taskBatchRunner = taskBatchRunner ?? throw new ArgumentNullException(nameof(taskBatchRunner));
            _appStatus = appStatus ?? throw new ArgumentNullException(nameof(appStatus));
            _pathProvider = pathProvider ?? throw new ArgumentNullException(nameof(pathProvider));

            _taskBatchRunner.StateChanged += OnRunnerStateChanged;
            _taskBatchRunner.MetricsChanged += OnRunnerMetricsChanged;
            _taskBatchRunner.StatusMessageChanged += OnRunnerStatusMessageChanged;

            InitTasks();
            InitLogs();

            Tasks.CollectionChanged += Tasks_CollectionChanged;
            Devices.CollectionChanged += Devices_CollectionChanged;

            _appStatus.ConnectedDeviceCount = 0;
            UpdateTaskStatus();
            UpdateAllSelectedState();
        }

        private void InitTasks()
        {
            foreach (var def in TaskCatalog.DefaultTasks)
            {
                AddTask(def.Name, def.Description, def.DefaultSelected, def.PipelineEntry);
            }
        }

        private void AddTask(string name, string desc, bool selected, string entry)
        {
            var task = new TaskItem
            {
                Name = name,
                Description = desc,
                IsSelected = selected,
                PipelineEntry = entry,
            };
            task.PropertyChanged += Task_PropertyChanged;
            Tasks.Add(task);
        }

        private void InitLogs()
        {
            AddLog("控制台已就绪，等待操作。");
            AddLog("系统初始化完成，等待扫描模拟器。");
        }

        private void Tasks_CollectionChanged(object? s, NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(SelectedTaskCount));
            OnPropertyChanged(nameof(TotalTaskCount));
            RunSelectedTasksCommand.NotifyCanExecuteChanged();
            UpdateAllSelectedState();
        }

        private void Devices_CollectionChanged(object? s, NotifyCollectionChangedEventArgs e)
        {
            NotifyConnectedDeviceCountChanged();
            ToggleConnectCommand.NotifyCanExecuteChanged();
            RescanCommand.NotifyCanExecuteChanged();
            RunSelectedTasksCommand.NotifyCanExecuteChanged();
        }

        private void NotifyConnectedDeviceCountChanged()
        {
            OnPropertyChanged(nameof(ConnectedDeviceCount));
            OnPropertyChanged(nameof(TargetDeviceText));
            _appStatus.ConnectedDeviceCount = ConnectedDeviceCount;
        }

        private void Task_PropertyChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TaskItem.IsSelected))
            {
                OnPropertyChanged(nameof(SelectedTaskCount));
                RunSelectedTasksCommand.NotifyCanExecuteChanged();
                UpdateAllSelectedState();
            }
        }

        private void Device_PropertyChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(EmulatorDevice.IsConnected))
            {
                NotifyConnectedDeviceCountChanged();
                ToggleConnectCommand.NotifyCanExecuteChanged();
                RunSelectedTasksCommand.NotifyCanExecuteChanged();
            }
            else if (e.PropertyName == nameof(EmulatorDevice.IsBusy))
            {
                ToggleConnectCommand.NotifyCanExecuteChanged();
                RescanCommand.NotifyCanExecuteChanged();
            }
        }

        partial void OnIsAllSelectedChanged(bool value)
        {
            if (_suppressAllSelected) return;
            _suppressAllSelected = true;
            try { foreach (var t in Tasks) t.IsSelected = value; }
            finally { _suppressAllSelected = false; }
        }

        private void UpdateAllSelectedState()
        {
            if (_suppressAllSelected) return;
            _suppressAllSelected = true;
            try { IsAllSelected = Tasks.Count > 0 && Tasks.All(t => t.IsSelected); }
            finally { _suppressAllSelected = false; }
        }

        private bool CanRescan() => !IsScanning && !IsRunningTasks && !Devices.Any(d => d.IsBusy);

        partial void OnIsScanningChanged(bool value)
        {
            RescanCommand.NotifyCanExecuteChanged();
            ToggleConnectCommand.NotifyCanExecuteChanged();
            RunSelectedTasksCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand(CanExecute = nameof(CanRescan))]
        private async Task RescanAsync()
        {
            if (IsRunningTasks || Devices.Any(d => d.IsBusy)) return;

            var previousScanCts = _scanCts;
            if (previousScanCts is not null)
            {
                try { previousScanCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            var scanCts = new CancellationTokenSource();
            _scanCts = scanCts;
            var ct = scanCts.Token;

            IsScanning = true;
            StatusText = "正在初始化工具包...";
            AddLog("开始扫描模拟器...");

            CancelAllPendingConnections();

            var existingDevices = Devices.ToList();
            Devices.Clear();
            foreach (var d in existingDevices)
            {
                d.PropertyChanged -= Device_PropertyChanged;
                await DisconnectDeviceAsync(d);
            }
            _appStatus.ConnectedDeviceCount = 0;
            _appStatus.SetAdbStatus(AdbLevel.Warn, "ADB 服务：检测中");

            try
            {
                var found = await _deviceService.ScanAsync(ct);
                foreach (var d in found)
                {
                    d.PropertyChanged += Device_PropertyChanged;
                    Devices.Add(d);
                }

                if (Devices.Count == 0)
                {
                    StatusText = "未找到设备 · 请确认模拟器已启动";
                    AddLog("未找到设备，请确认模拟器已启动。", LogLevel.Warning);
                }
                else
                {
                    StatusText = $"找到 {Devices.Count} 个设备 · 点击「连接」建立 ADB 连接";
                    AddLog($"已识别 {Devices.Count} 台模拟器，等待手动连接。", LogLevel.Success);
                }
                _appStatus.SetAdbStatus(AdbLevel.Ok, "ADB 服务：正常");
            }
            catch (OperationCanceledException)
            {
                AddLog("扫描已取消。", LogLevel.Warning);
                _appStatus.SetAdbStatus(AdbLevel.Idle, "ADB 服务：未检测");
            }
            catch (Exception ex)
            {
                StatusText = $"扫描失败：{ex.Message}";
                AddLog($"扫描失败：{ex.Message}", LogLevel.Error, exception: ex);
                _appStatus.SetAdbStatus(AdbLevel.Error, "ADB 服务：异常");
            }
            finally
            {
                if (ReferenceEquals(_scanCts, scanCts))
                    _scanCts = null;
                scanCts.Dispose();
                IsScanning = false;
            }
        }

        private bool CanToggleConnect(EmulatorDevice? device)
        {
            if (device is null || device.IsBusy || IsRunningTasks || IsScanning)
                return false;

            if (device.IsConnected)
                return true;

            return !Devices.Any(d => !ReferenceEquals(d, device) && (d.IsConnected || d.IsBusy));
        }

        [RelayCommand(CanExecute = nameof(CanToggleConnect))]
        private async Task ToggleConnectAsync(EmulatorDevice? device)
        {
            if (device is null || device.IsBusy || IsScanning) return;

            if (device.IsConnected)
            {
                device.IsBusy = true;
                try
                {
                    await DisconnectDeviceAsync(device);
                    StatusText = $"{device.EmulatorName} 已断开";
                    AddLog($"{device.EmulatorName} 已断开连接。", LogLevel.Warning);
                }
                finally
                {
                    device.IsBusy = false;
                }
                return;
            }

            if (IsRunningTasks) return;

            var otherActiveDevice = Devices.FirstOrDefault(
                d => !ReferenceEquals(d, device) && (d.IsConnected || d.IsBusy));
            if (otherActiveDevice is not null)
            {
                StatusText = $"当前仅支持同时连接 1 台设备，请先断开 {otherActiveDevice.EmulatorName}";
                AddLog($"已存在活跃设备 {otherActiveDevice.EmulatorName}，请先断开后再连接其他模拟器。", LogLevel.Warning);
                return;
            }

            if (!device.HasDeviceInfo)
            {
                StatusText = "设备信息缺失，请重新扫描";
                AddLog("设备信息缺失，请重新扫描。", LogLevel.Warning);
                return;
            }

            device.IsBusy = true;
            device.ConnectionState = DeviceConnectionState.Connecting;
            device.ConnectionStatus = "连接中...";
            AddLog($"正在连接 {device.EmulatorName}（端口 {device.AdbPort}）...");

            var connectCts = new CancellationTokenSource();
            if (_connectCtsMap.TryGetValue(device, out var previousConnectCts))
            {
                try { previousConnectCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            _connectCtsMap[device] = connectCts;
            var gateAcquired = false;

            try
            {
                await _controllerGate.WaitAsync(connectCts.Token);
                gateAcquired = true;

                var ok = await _deviceService.ConnectAsync(device, TimeSpan.FromSeconds(10), connectCts.Token);
                if (ok)
                {
                    device.IsConnected = true;
                    device.ConnectionState = DeviceConnectionState.Connected;
                    device.ConnectionStatus = "已连接";
                    StatusText = $"✅ {device.EmulatorName} 连接成功（未加载资源，未执行任务）";
                    AddLog($"{device.EmulatorName} 连接成功，分辨率 {device.Resolution}。", LogLevel.Success);
                }
                else
                {
                    device.ConnectionState = DeviceConnectionState.Timeout;
                    device.ConnectionStatus = "连接超时";
                    StatusText = $"❌ {device.EmulatorName} 连接超时，请检查 ADB 端口或模拟器状态";
                    AddLog($"{device.EmulatorName} 连接超时，请检查 ADB 端口或模拟器状态。", LogLevel.Error);
                }
            }
            catch (OperationCanceledException)
            {
                device.ConnectionState = DeviceConnectionState.Disconnected;
                device.ConnectionStatus = "未连接";
                StatusText = $"{device.EmulatorName} 连接已取消";
                AddLog($"连接 {device.EmulatorName} 已取消。", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                device.ConnectionState = DeviceConnectionState.Failed;
                device.ConnectionStatus = "连接失败";
                StatusText = $"发生错误：{ex.Message}";
                AddLog($"连接 {device.EmulatorName} 发生错误：{ex.Message}", LogLevel.Error, exception: ex);
            }
            finally
            {
                if (gateAcquired)
                    _controllerGate.Release();

                if (_connectCtsMap.TryGetValue(device, out var registeredCts)
                    && ReferenceEquals(registeredCts, connectCts))
                {
                    _connectCtsMap.TryRemove(device, out _);
                }
                connectCts.Dispose();

                device.IsBusy = false;
            }
        }

        private void CancelAllPendingConnections()
        {
            foreach (var pair in _connectCtsMap.ToArray())
            {
                try { pair.Value.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }

        private async Task DisconnectDeviceAsync(EmulatorDevice device)
        {
            if (IsRunningTasks || _taskBatchRunner.IsRunning || ReferenceEquals(_activeDevice, device))
            {
                AddLog("检测到任务正在运行，正在停止任务后再断开设备...", LogLevel.Warning);
                await _taskBatchRunner.CancelAndWaitAsync();
            }

            await _controllerGate.WaitAsync();
            try
            {
                _deviceService.Disconnect(device);
            }
            finally
            {
                _controllerGate.Release();
            }
        }

        private bool CanRunTasks() =>
            !IsScanning && !IsRunningTasks &&
            Tasks.Any(t => t.IsSelected && !string.IsNullOrWhiteSpace(t.PipelineEntry)) &&
            Devices.Any(d => d.IsConnected && d.Controller is not null);

        private bool CanStopTasks() => IsRunningTasks;

        partial void OnIsRunningTasksChanged(bool value)
        {
            RescanCommand.NotifyCanExecuteChanged();
            ToggleConnectCommand.NotifyCanExecuteChanged();
            RunSelectedTasksCommand.NotifyCanExecuteChanged();
            StopTasksCommand.NotifyCanExecuteChanged();
            UpdateTaskStatus();
        }

        public bool CanRunFishingTask() =>
            !IsScanning && !IsRunningTasks &&
            Devices.Any(d => d.IsConnected && d.Controller is not null);

        public Task RunFishingTaskAsync()
        {
            var fishingTask = Tasks.FirstOrDefault(t =>
                string.Equals(t.PipelineEntry, AppConstants.FishingEntry, StringComparison.Ordinal));
            if (fishingTask is null)
            {
                AddLog("未找到阿超钓鱼任务定义。", LogLevel.Error);
                return Task.CompletedTask;
            }

            return RunSpecificTasksAsync([fishingTask]);
        }

        public void RequestStopTasks() => _taskBatchRunner.RequestStop();

        private async Task RunSpecificTasksAsync(System.Collections.Generic.IReadOnlyList<TaskItem> selected)
        {
            if (IsScanning || IsRunningTasks)
                return;

            var device = Devices.FirstOrDefault(d => d.IsConnected && d.Controller is not null);
            if (device?.Controller is null)
            {
                AddLog("未找到已连接设备，无法执行任务。", LogLevel.Warning);
                return;
            }

            var bundlePath = _pathProvider.TemplateDirectory;
            if (string.IsNullOrWhiteSpace(bundlePath) || !Directory.Exists(bundlePath))
            {
                AddLog($"Bundle 路径无效：{bundlePath}", LogLevel.Error);
                return;
            }

            if (selected.Count == 0)
            {
                AddLog("未勾选任何任务。", LogLevel.Warning);
                return;
            }

            var gateAcquired = false;
            IsRunningTasks = true;

            try
            {
                await _controllerGate.WaitAsync();
                gateAcquired = true;

                if (!device.IsConnected || device.Controller is null)
                {
                    AddLog("目标设备已断开连接，无法执行任务。", LogLevel.Warning);
                    return;
                }

                _activeDevice = device;
                await _taskBatchRunner.RunBatchAsync(device.Controller, bundlePath, selected);
            }
            finally
            {
                _activeDevice = null;

                if (gateAcquired)
                    _controllerGate.Release();

                IsRunningTasks = false;
                UpdateTaskStatus();
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunTasks))]
        private async Task RunSelectedTasksAsync()
        {
            var selected = Tasks.Where(t => t.IsSelected && !string.IsNullOrEmpty(t.PipelineEntry)).ToList();
            await RunSpecificTasksAsync(selected);
        }

        [RelayCommand(CanExecute = nameof(CanStopTasks))]
        private void StopTasks() => _taskBatchRunner.RequestStop();

        [RelayCommand]
        private void ClearLog() => _logService.Clear();

        public void AddLog(string message, LogLevel level = LogLevel.Info, bool isDebug = false, Exception? exception = null)
            => _logService.Log(message, level, isDebug, exception, nameof(HomePageViewModel));

        private void OnRunnerStateChanged() => UpdateTaskStatus();

        private void OnRunnerMetricsChanged(Guid batchExecutionId) => UpdateOverallMetrics(batchExecutionId);

        private void OnRunnerStatusMessageChanged(string message) => StatusText = message;

        private void UpdateTaskStatus()
        {
            var executions = _taskBatchRunner.LatestExecutions;
            string statusText;
            TaskRunStatus status;

            if (IsRunningTasks || _taskBatchRunner.IsRunning)
            {
                var activeTaskName = _taskBatchRunner.ActiveTask?.Name;
                status = TaskRunStatus.Running;
                statusText = string.IsNullOrWhiteSpace(activeTaskName)
                    ? "执行中"
                    : $"执行中（{activeTaskName}）";
            }
            else if (executions.Count == 0)
            {
                status = TaskRunStatus.Idle;
                statusText = "就绪";
            }
            else if (executions.Any(execution => execution.Status == TaskRunStatus.Failed))
            {
                status = TaskRunStatus.Failed;
                statusText = "失败";
            }
            else if (executions.Any(execution => execution.Status == TaskRunStatus.Canceled))
            {
                status = TaskRunStatus.Canceled;
                statusText = "已取消";
            }
            else if (executions.All(execution => execution.Status == TaskRunStatus.Completed))
            {
                status = TaskRunStatus.Completed;
                statusText = "已完成";
            }
            else
            {
                var finished = executions.Count(execution => execution.Status == TaskRunStatus.Completed);
                if (finished > 0)
                {
                    status = TaskRunStatus.PartialCompleted;
                    statusText = $"部分完成（{finished}/{executions.Count}）";
                }
                else
                {
                    status = TaskRunStatus.Running;
                    statusText = "执行中";
                }
            }

            OverallStatus = status;
            OverallTaskStatus = statusText;
            _appStatus.TaskStatusText = $"任务状态：{statusText}";
            UpdateOverallMetrics(_taskBatchRunner.LatestBatchExecutionId);
        }

        private void UpdateOverallMetrics(Guid batchExecutionId)
        {
            if (batchExecutionId != _taskBatchRunner.LatestBatchExecutionId)
                return;

            var executions = _taskBatchRunner.LatestExecutions;
            OverallSuccessCount = executions.Count(execution => execution.Status == TaskRunStatus.Completed);
            OverallFailureCount = executions.Count(execution => execution.Status == TaskRunStatus.Failed);

            var completedProgress = executions.Sum(execution =>
                execution.Status is TaskRunStatus.Completed or TaskRunStatus.Failed or TaskRunStatus.Canceled
                    ? 100
                    : Math.Clamp(execution.Progress, 0, 100));
            var progress = executions.Count == 0 ? 0 : completedProgress / executions.Count;
            OverallProgress = progress;
            OverallProgressText = $"{Math.Round(progress)}%";
            OverallElapsedText = $"{_taskBatchRunner.BatchElapsed.TotalSeconds:F1}s";
        }

        public Task CleanupAsync(TimeSpan? shutdownTimeout = null)
        {
            lock (_cleanupSync)
            {
                return _cleanupTask ??= CleanupCoreAsync(shutdownTimeout ?? TimeSpan.FromSeconds(5));
            }
        }

        private async Task CleanupCoreAsync(TimeSpan effectiveTimeout)
        {
            if (IsRunningTasks || _taskBatchRunner.IsRunning)
            {
                StatusText = "正在停止任务…";
                _appStatus.TaskStatusText = "任务状态：正在停止任务…";
                AddLog("正在停止运行中的任务并释放设备资源...", LogLevel.Warning);
            }

            var scanCts = _scanCts;
            if (scanCts is not null)
            {
                try { scanCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            CancelAllPendingConnections();

            var stoppedGracefully = await _taskBatchRunner.CancelAndWaitAsync(effectiveTimeout);

            _taskBatchRunner.StateChanged -= OnRunnerStateChanged;
            _taskBatchRunner.MetricsChanged -= OnRunnerMetricsChanged;
            _taskBatchRunner.StatusMessageChanged -= OnRunnerStatusMessageChanged;

            Tasks.CollectionChanged -= Tasks_CollectionChanged;
            Devices.CollectionChanged -= Devices_CollectionChanged;

            foreach (var t in Tasks) t.PropertyChanged -= Task_PropertyChanged;

            var existingDevices = Devices.ToList();
            Devices.Clear();

            var gateTimeout = stoppedGracefully ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(500);
            var gateAcquired = await _controllerGate.WaitAsync(gateTimeout);
            try
            {
                var activeDeviceSnapshot = Volatile.Read(ref _activeDevice);
                foreach (var d in existingDevices)
                {
                    d.PropertyChanged -= Device_PropertyChanged;
                    if (gateAcquired)
                    {
                        _deviceService.Disconnect(d);
                    }
                    else if (ReferenceEquals(d, activeDeviceSnapshot) || !stoppedGracefully)
                    {
                        d.Controller = null;
                        d.IsConnected = false;
                        d.ConnectionState = DeviceConnectionState.Disconnected;
                        d.ConnectionStatus = "未连接";
                        d.Resolution = "—";
                        AddLog($"设备 {d.EmulatorName} 的底层任务尚未完全停止，已跳过并发释放控制器以避免原生访问冲突。", LogLevel.Warning);
                    }
                    else
                    {
                        var controller = d.Controller;
                        d.Controller = null;
                        d.IsConnected = false;
                        d.ConnectionState = DeviceConnectionState.Disconnected;
                        d.ConnectionStatus = "未连接";
                        d.Resolution = "—";
                        if (controller is not null)
                        {
                            try
                            {
                                await Task.Run(() => controller.Dispose()).WaitAsync(TimeSpan.FromSeconds(1));
                            }
                            catch (Exception ex)
                            {
                                AddLog($"退出兜底释放设备 {d.EmulatorName} 控制器失败：{ex.Message}", LogLevel.Warning, isDebug: true, exception: ex);
                            }
                        }
                    }
                }
            }
            finally
            {
                if (gateAcquired)
                    _controllerGate.Release();
            }

            NotifyConnectedDeviceCountChanged();

            _appStatus.ConnectedDeviceCount = 0;
            _appStatus.SetAdbStatus(AdbLevel.Idle, "ADB 服务：未检测");

            await _logService.DisposeAsync();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _controllerGate.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
