using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using VeKit.Models;
using VeKit.Services;
using VeKit.ViewModels;

namespace VeKit.Tests;

internal static class CoreTests
{
    public static Task JsonSettingsService_SaveLoadAndAgreementVersionAsync()
    {
        using var scope = new TempDirScope();
        var pathProvider = new VeKitPathProvider(scope.RootPath);
        var svc = new JsonSettingsService(pathProvider, NullLogger<JsonSettingsService>.Instance);

        AssertEqual(false, svc.HasAcceptedAgreement(), "初始状态不应已同意协议");

        Directory.CreateDirectory(pathProvider.ConfigDirectory);
        File.WriteAllText(pathProvider.SettingsFilePath, "{\"Theme\":\"Dark\",\"MinimizeToTray\":true,\"AgreementAccepted\":true}", Encoding.UTF8);
        AssertEqual(true, svc.HasAcceptedAgreement(), "旧版 v1.0 仅 bool 字段应向后兼容");

        svc.MarkAgreementAccepted();
        var loaded = svc.Load() ?? throw new Exception("读取保存后的配置返回 null");
        AssertEqual("Dark", loaded.Theme, "Theme 应保持不变");
        AssertEqual(true, loaded.MinimizeToTray, "MinimizeToTray 应保持不变");
        AssertEqual("1.0", loaded.AcceptedAgreementVersion, "AcceptedAgreementVersion 应写入当前版本");

        loaded.AcceptedAgreementVersion = "0.9";
        svc.Save(loaded);
        AssertEqual(false, svc.HasAcceptedAgreement(), "旧协议版本号应要求重新确认");
        return Task.CompletedTask;
    }

    public static Task JsonSettingsService_CorruptBackupFallbackAsync()
    {
        using var scope = new TempDirScope();
        var pathProvider = new VeKitPathProvider(scope.RootPath);
        Directory.CreateDirectory(pathProvider.ConfigDirectory);
        File.WriteAllText(pathProvider.SettingsFilePath, "{ broken json !!!", Encoding.UTF8);

        var svc = new JsonSettingsService(pathProvider, NullLogger<JsonSettingsService>.Instance);
        var loaded = svc.Load() ?? throw new Exception("损坏配置应回退默认对象");

        AssertEqual("System", loaded.Theme, "损坏配置应回退默认主题");
        AssertTrue(File.Exists(Path.Combine(pathProvider.ConfigDirectory, "settings.json.corrupt")), "应生成损坏备份文件");
        return Task.CompletedTask;
    }

    public static async Task DiagnosticBundleService_RedactsUserProfileAcrossAllLogsAsync()
    {
        using var scope = new TempDirScope();
        var pathProvider = new VeKitPathProvider(scope.RootPath);
        Directory.CreateDirectory(pathProvider.LogsDirectory);
        Directory.CreateDirectory(Path.Combine(pathProvider.ConfigDirectory, "debug"));

        var fakeUser = "SecretTester999";
        var jsonlContent =
            $"{{\"Message\":\"模板路径 C:\\\\Users\\\\{fakeUser}\\\\AppData\\\\Local\\\\VeKit\\\\Template\"}}\n" +
            $"{{\"Message\":\"普通路径 D:\\Users\\{fakeUser}\\Desktop\\file.txt\"}}\n";
        File.WriteAllText(Path.Combine(pathProvider.LogsDirectory, "vekit-20261204.jsonl"), jsonlContent, Encoding.UTF8);
        File.WriteAllText(Path.Combine(pathProvider.LogsDirectory, "crash-20261204.log"), $"Path=C:/Users/{fakeUser}/VeKit", Encoding.UTF8);
        File.WriteAllText(Path.Combine(pathProvider.ConfigDirectory, "debug", "maafw.log"), $"Log at C:\\Users\\{fakeUser}\\maa.log", Encoding.UTF8);
        File.WriteAllText(pathProvider.SettingsFilePath, $"{{\"Theme\":\"Dark\",\"api_key\":\"my-secret\",\"userPath\":\"C:\\\\Users\\\\{fakeUser}\\\\x\"}}", Encoding.UTF8);

        var svc = new DiagnosticBundleService(pathProvider, NullLogger<DiagnosticBundleService>.Instance);
        var zipPath = Path.Combine(scope.RootPath, "diag.zip");
        var result = await svc.ExportAsync(zipPath);

        AssertTrue(File.Exists(zipPath), "诊断包 zip 应生成");
        AssertTrue(result.IncludedFileCount >= 4, "应包含日志、配置与清单");

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var text = reader.ReadToEnd();
            AssertTrue(!text.Contains(fakeUser, StringComparison.OrdinalIgnoreCase), $"条目 {entry.FullName} 仍泄露用户名！");
            AssertTrue(!text.Contains("my-secret", StringComparison.Ordinal), $"条目 {entry.FullName} 仍泄露敏感密钥！");
        }
    }

    public static Task TaskExecution_MonotonicProgressAndTerminalGuardAsync()
    {
        var exec = new TaskExecution(Guid.NewGuid(), Guid.NewGuid());
        AssertEqual(false, exec.TrySetProgress(50), "Idle 状态不应允许设置进度");

        AssertEqual(true, exec.TrySetStatus(TaskRunStatus.Running), "应成功切换至 Running");
        AssertEqual(true, exec.TrySetProgress(30), "应成功设置进度 30");
        AssertEqual(30d, exec.Progress, "Progress 应为 30");
        AssertEqual(false, exec.TrySetProgress(20), "进度不应回退");
        AssertEqual(true, exec.TrySetProgress(150), "超过 100 应钳制到 100");
        AssertEqual(100d, exec.Progress, "Progress 应钳制在 100");

        AssertEqual(true, exec.TrySetStatus(TaskRunStatus.Completed), "应成功进入终态 Completed");
        AssertEqual(false, exec.TrySetStatus(TaskRunStatus.Failed), "终态不可被覆写为 Failed");
        return Task.CompletedTask;
    }

    public static async Task TaskBatchRunner_BatchLifecycleAndProgressAsync()
    {
        var dispatcher = new ImmediateDispatcherService();
        using var logService = new LogService(dispatcher, new NullLogStorageService());
        var fakeSession = new FakeMaaTaskSession();
        var factory = new FakeMaaTaskSessionFactory(fakeSession);
        var runner = new TaskBatchRunner(logService, dispatcher, factory);

        var t1 = new TaskItem { Name = "日常签到", PipelineEntry = "DailyCheckInEntry", IsSelected = true };
        var t2 = new TaskItem { Name = "元宝树", PipelineEntry = "YuanbaoTreeEntry", IsSelected = true };

        fakeSession.OnRun = (entry, _) =>
        {
            fakeSession.Emit("Tasker.Task.Starting", $"{{\"task_id\":101,\"entry\":\"{entry}\"}}");
            fakeSession.Emit("Node.Recognition.Starting", "{\"task_id\":101}");
            fakeSession.Emit("Node.Recognition.Succeeded", "{\"task_id\":101}");
            fakeSession.Emit("Node.Action.Starting", "{\"task_id\":101}");
            fakeSession.Emit("Node.Action.Succeeded", "{\"task_id\":101}");
            fakeSession.Emit("Node.Action.Succeeded", "{\"task_id\":101}");
            fakeSession.Emit("Node.Action.Succeeded", "{\"task_id\":999}");
            return Task.FromResult(true);
        };

        using var controller = new FakeDeviceController();
        await runner.RunBatchAsync(controller, "fake-bundle", [t1, t2]);

        AssertEqual(false, runner.IsRunning, "批次结束后 IsRunning 应为 false");
        AssertEqual(TaskRunStatus.Completed, t1.LatestExecution.Status, "任务 1 应为 Completed");
        AssertEqual(100d, t1.LatestExecution.Progress, "任务 1 进度应为 100");
        AssertEqual(TaskRunStatus.Completed, t2.LatestExecution.Status, "任务 2 应为 Completed");
        AssertEqual(1, fakeSession.DisposeCount, "底层 Session 应在 finally 中释放一次");
    }

    public static async Task TaskBatchRunner_CancelAndStopAsync()
    {
        var dispatcher = new ImmediateDispatcherService();
        using var logService = new LogService(dispatcher, new NullLogStorageService());
        var startedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeSession = new FakeMaaTaskSession
        {
            OnRun = async (_, ct) =>
            {
                startedTcs.TrySetResult(true);
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return true;
            }
        };

        var runner = new TaskBatchRunner(logService, dispatcher, new FakeMaaTaskSessionFactory(fakeSession));
        var t1 = new TaskItem { Name = "长任务", PipelineEntry = "LongEntry", IsSelected = true };
        var t2 = new TaskItem { Name = "待执行任务", PipelineEntry = "NextEntry", IsSelected = true };

        using var controller = new FakeDeviceController();
        var batchTask = runner.RunBatchAsync(controller, "fake-bundle", [t1, t2]);
        await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await runner.RunBatchAsync(controller, "fake-bundle", [t2]);

        var stopped = await runner.CancelAndWaitAsync(TimeSpan.FromSeconds(2));
        await batchTask.WaitAsync(TimeSpan.FromSeconds(2));

        AssertEqual(true, stopped, "取消后应优雅停止");
        AssertEqual(TaskRunStatus.Canceled, t1.LatestExecution.Status, "运行中任务应标记 Canceled");
        AssertEqual(TaskRunStatus.Canceled, t2.LatestExecution.Status, "未开始的后续任务应标记 Canceled");
    }

    public static Task LogService_BatchFlushTrimDebugAndNoDeadlockDisposeAsync()
    {
        var dispatcher = new ImmediateDispatcherService();
        var storage = new NullLogStorageService();
        var logService = new LogService(dispatcher, storage);

        for (var i = 0; i < 520; i++)
        {
            logService.Log($"msg-{i}", isDebug: i % 2 == 0);
        }

        AssertEqual(500, logService.Logs.Count, "Logs 上限应裁剪在 500 条");
        AssertEqual(250, logService.VisibleLogs.Count, "默认关闭调试日志时仅展示非 Debug 条目");

        logService.DebugLogEnabled = true;
        AssertEqual(500, logService.VisibleLogs.Count, "开启 DebugLogEnabled 后应动态重建显示全部 500 条");

        var previousSyncCtx = SynchronizationContext.Current;
        var trappingCtx = new BlockingTrapSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(trappingCtx);
        try
        {
            var disposeTask = Task.Run(() =>
            {
                SynchronizationContext.SetSynchronizationContext(trappingCtx);
                logService.Dispose();
            });
            AssertTrue(disposeTask.Wait(TimeSpan.FromSeconds(3)), "LogService.Dispose() 在单线程同步上下文中不应死锁");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSyncCtx);
        }

        return Task.CompletedTask;
    }

    public static async Task HomePageViewModel_SingleActiveDeviceAndIdempotentCleanupAsync()
    {
        using var scope = new TempDirScope();
        var dispatcher = new ImmediateDispatcherService();
        using var logService = new LogService(dispatcher, new NullLogStorageService());
        var appStatus = new AppStatus();
        var pathProvider = new VeKitPathProvider(scope.RootPath);
        var runner = new TaskBatchRunner(logService, dispatcher, new FakeMaaTaskSessionFactory(new FakeMaaTaskSession()));
        var deviceService = new FakeDeviceService();

        using var vm = new HomePageViewModel(deviceService, logService, runner, appStatus, pathProvider);
        await vm.RescanCommand.ExecuteAsync(null);
        AssertEqual(2, vm.Devices.Count, "扫描应返回 2 台模拟设备");
        AssertEqual("目标设备：未连接", vm.TargetDeviceText, "未连接时文案应为未连接");

        await vm.ToggleConnectCommand.ExecuteAsync(vm.Devices[0]);
        AssertEqual(true, vm.Devices[0].IsConnected, "设备 1 应连接成功");
        AssertEqual($"目标设备：{vm.Devices[0].EmulatorName}", vm.TargetDeviceText, "目标设备文案应显示已连接设备名");
        AssertEqual(false, vm.ToggleConnectCommand.CanExecute(vm.Devices[1]), "单活跃设备策略下设备 2 连接按钮应禁用");
        AssertEqual(true, vm.ToggleConnectCommand.CanExecute(vm.Devices[0]), "已连接设备 1 应允许断开");

        var c1 = vm.CleanupAsync(TimeSpan.FromSeconds(2));
        var c2 = vm.CleanupAsync(TimeSpan.FromSeconds(2));
        AssertTrue(ReferenceEquals(c1, c2), "CleanupAsync 应幂等返回同一任务实例");
        await Task.WhenAll(c1, c2);
        AssertEqual(0, vm.Devices.Count, "清理后设备列表应清空");
    }

    public static Task AppStatus_EnumStateAndNotificationsAsync()
    {
        var status = new AppStatus();
        var changed = new List<string?>();
        status.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        status.SetAdbStatus(AdbLevel.Ok, "ADB 服务：正常");
        status.ConnectedDeviceCount = 1;

        AssertEqual(AdbLevel.Ok, status.AdbLevel, "AdbLevel 应更新为 Ok");
        AssertEqual("已连接设备：1 台", status.ConnectedDeviceText, "已连接设备文案应同步");
        AssertTrue(changed.Contains(nameof(AppStatus.AdbLevel)), "应触发 AdbLevel 通知");
        AssertTrue(changed.Contains(nameof(AppStatus.ConnectedDeviceText)), "应触发 ConnectedDeviceText 通知");
        return Task.CompletedTask;
    }

    public static Task VeKitPathProvider_TemplateSyncFastPathAndUpdateAsync()
    {
        using var scope = new TempDirScope();
        var appData = Path.Combine(scope.RootPath, "AppData");
        var bundle = Path.Combine(scope.RootPath, "Bundle");
        Directory.CreateDirectory(Path.Combine(bundle, "pipeline"));
        var sampleFile = Path.Combine(bundle, "pipeline", "test.json");
        File.WriteAllText(sampleFile, "{\"v\":1}", Encoding.UTF8);

        var provider = new VeKitPathProvider(appData, bundle);
        var notices1 = provider.InitializeStorage();
        AssertTrue(notices1.Count > 0, "首次同步应产生更新提示");

        var notices2 = provider.InitializeStorage();
        AssertEqual(0, notices2.Count, "未变更时二次同步应跳过且无更新提示");

        File.WriteAllText(sampleFile, "{\"v\":2,\"updated\":true}", Encoding.UTF8);
        var notices3 = provider.InitializeStorage();
        AssertTrue(notices3.Count > 0, "内容变更后应触发重新同步");
        return Task.CompletedTask;
    }

    public static Task VeKitBundle_PipelinesValidJsonAndCoreTemplatesExistAsync()
    {
        var bundleRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VeKit", "VeKitBundle"));
        var pipelineDir = Path.Combine(bundleRoot, "pipeline");
        var imageDir = Path.Combine(bundleRoot, "image");
        AssertTrue(Directory.Exists(pipelineDir), $"Pipeline 目录应存在：{pipelineDir}");

        var missingAssets = new List<string>();
        foreach (var file in Directory.EnumerateFiles(pipelineDir, "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            foreach (var node in doc.RootElement.EnumerateObject())
            {
                if (!node.Value.TryGetProperty("recognition", out var rec)) continue;
                if (!rec.TryGetProperty("param", out var param)) continue;
                if (!param.TryGetProperty("template", out var tpl) || tpl.ValueKind != JsonValueKind.String) continue;

                var rel = tpl.GetString()!;
                var full = Path.Combine(imageDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                    missingAssets.Add($"{Path.GetFileName(file)} -> {rel}");
            }
        }

        var nonMonthlyMissing = missingAssets.Where(m => !m.StartsWith("MonthlyCard.json", StringComparison.OrdinalIgnoreCase)).ToList();
        AssertEqual(0, nonMonthlyMissing.Count, $"存在非预期的缺失模板图：{string.Join(", ", nonMonthlyMissing)}");
        return Task.CompletedTask;
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message} (expected={expected}, actual={actual})");
    }

    private sealed class TempDirScope : IDisposable
    {
        public string RootPath { get; } = Path.Combine(Path.GetTempPath(), $"VeKitTests_{Guid.NewGuid():N}");

        public TempDirScope() => Directory.CreateDirectory(RootPath);

        public void Dispose()
        {
            try { if (Directory.Exists(RootPath)) Directory.Delete(RootPath, recursive: true); }
            catch { }
        }
    }

    private sealed class ImmediateDispatcherService : IDispatcherService
    {
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
        public void BeginInvoke(Action action) => action();
    }

    private sealed class NullLogStorageService : ILogStorageService
    {
        public event Action<Exception>? OnWriteError { add { } remove { } }
        public void Write(LogEntry entry) { }
        public async ValueTask DisposeAsync()
        {
            await Task.Delay(20).ConfigureAwait(false);
        }
        public void Dispose() { }
    }

    private sealed class BlockingTrapSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("不允许在阻塞同步释放期间切回 UI SynchronizationContext！");
    }

    private sealed class FakeDeviceController : IDeviceController
    {
        public bool IsConnected { get; private set; } = true;
        public void Dispose() => IsConnected = false;
    }

    private sealed class FakeMaaTaskSession : IMaaTaskSession
    {
        public event Action<string, string>? OnMessage;
        public Func<string, CancellationToken, Task<bool>>? OnRun { get; set; }
        public int DisposeCount { get; private set; }

        public void Emit(string message, string details) => OnMessage?.Invoke(message, details);

        public Task<bool> RunAsync(string entry, CancellationToken externalCt = default)
            => OnRun is not null ? OnRun(entry, externalCt) : Task.FromResult(true);

        public void Abort() { }

        public void Dispose() => DisposeCount++;
    }

    private sealed class FakeMaaTaskSessionFactory : IMaaTaskSessionFactory
    {
        private readonly IMaaTaskSession _session;
        public FakeMaaTaskSessionFactory(IMaaTaskSession session) => _session = session;
        public Task<IMaaTaskSession> CreateAsync(IDeviceController controller, string bundlePath) => Task.FromResult(_session);
    }

    private sealed class FakeDeviceService : IDeviceService
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResetInitializationStateAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<List<EmulatorDevice>> ScanAsync(CancellationToken ct = default)
            => Task.FromResult(new List<EmulatorDevice>
            {
                new() { DeviceHandle = new object(), EmulatorName = "MuMu-1", AdbPort = ":16384" },
                new() { DeviceHandle = new object(), EmulatorName = "MuMu-2", AdbPort = ":16416" },
            });

        public Task<bool> ConnectAsync(EmulatorDevice device, TimeSpan timeout, CancellationToken ct = default)
        {
            device.Controller = new FakeDeviceController();
            device.Resolution = "1280 × 720";
            return Task.FromResult(true);
        }

        public void Disconnect(EmulatorDevice device)
        {
            device.Controller?.Dispose();
            device.Controller = null;
            device.IsConnected = false;
            device.ConnectionState = DeviceConnectionState.Disconnected;
            device.ConnectionStatus = "未连接";
            device.Resolution = "—";
        }
    }
}
