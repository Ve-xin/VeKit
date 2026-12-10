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
using VeKit.Services.Fishing;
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

    public static Task FishingSettings_PersistenceParseAndNormalizeAsync()
    {
        using var scope = new TempDirScope();
        var pathProvider = new VeKitPathProvider(scope.RootPath);
        var svc = new JsonSettingsService(pathProvider, NullLogger<JsonSettingsService>.Instance);

        AssertTrue(FishingPoint.TryParse("1320， 722", out var pt), "应支持全角逗号坐标解析");
        AssertEqual(1320, pt.X, "X 应解析正确");
        AssertEqual(722, pt.Y, "Y 应解析正确");
        AssertTrue(FishingSwipe.TryParse("1344,760,1344,360,260", out var sw), "应支持 5 元滑动轨迹解析");
        AssertEqual(260, sw.DurationMs, "滑动时长应解析正确");

        var settings = UserSettings.CreateDefault();
        settings.Fishing.TargetCycles = 9999;
        settings.Fishing.HoldMs = 2650;
        settings.Fishing.ClickPerSec = 3.5;
        settings.Fishing = settings.Fishing.Normalize();
        AssertEqual(999, settings.Fishing.TargetCycles, "TargetCycles 应被钳制到 999");

        svc.Save(settings);
        var loaded = svc.Load() ?? throw new Exception("读取保存后的 FishingSettings 返回 null");
        AssertEqual(999, loaded.Fishing.TargetCycles, "Fishing.TargetCycles 应持久化");
        AssertEqual(2650, loaded.Fishing.HoldMs, "Fishing.HoldMs 应持久化");
        AssertEqual(3.5, loaded.Fishing.ClickPerSec, "Fishing.ClickPerSec 应持久化");
        return Task.CompletedTask;
    }

    public static Task FishingVision_BarStateCreamRatioAndUseButtonAsync()
    {
        // 1. Force bar with a 10px tick gap across x=460..1030
        var barBytes = new byte[1600 * 900 * 3];
        for (var y = 78; y < 98; y++)
        {
            for (var x = 460; x <= 1030; x++)
            {
                if (x >= 968 && x <= 977) continue; // simulated threshold vertical line gap (10px <= 25px)
                var off = (y * 1600 + x) * 3;
                barBytes[off] = 20;      // B
                barBytes[off + 1] = 200; // G
                barBytes[off + 2] = 240; // R -> bright yellow-orange HSV (S~234, V=240)
            }
        }
        var barFrame = new BgrImage(1600, 900, barBytes);
        var fill = FishingVision.AnalyzeBarState(barFrame);
        AssertEqual(1030, fill, "跨越阈值竖线间隙后力度条右边缘应读到 1030");

        var emptyFrame = new BgrImage(1600, 900, new byte[1600 * 900 * 3]);
        AssertEqual((int?)null, FishingVision.AnalyzeBarState(emptyFrame), "空画面不应读出力度条");
        AssertEqual(true, FishingVision.ShouldPause(1045, 1045, 950), "fill>=high && fill>low 应触发降压");
        AssertEqual(false, FishingVision.ShouldPause(1045, 1045, 1050), "low>=high 时应关闭降压");

        // 2. Cream bait panel + golden "使用" button (skip narrow "使用中")
        var panelBytes = new byte[1600 * 900 * 3];
        for (var y = 120; y < 780; y++)
        {
            for (var x = 350; x < 1280; x++)
            {
                var off = (y * 1600 + x) * 3;
                panelBytes[off] = 175;     // B
                panelBytes[off + 1] = 215; // G
                panelBytes[off + 2] = 230; // R -> cream HSV (H~23, S~61, V=230)
            }
        }
        // Small narrow label ("使用中", 80x40) at y=220..260 -> should be skipped
        FillBgrRect(panelBytes, 1600, 1060, 220, 80, 40, b: 30, g: 190, r: 245);
        // Real golden button ("使用", 170x60) at x=1020..1190, y=380..440
        FillBgrRect(panelBytes, 1600, 1020, 380, 170, 60, b: 30, g: 190, r: 245);

        var panelFrame = new BgrImage(1600, 900, panelBytes);
        var cream = FishingVision.ComputeCreamRatio(panelFrame);
        AssertTrue(cream > 0.18, $"鱼饵面板米色占比应 > 0.18，实际 {cream:F3}");
        var useBtn = FishingVision.FindUseButton(panelFrame);
        AssertTrue(useBtn is not null, "应定位到可用的金色「使用」按钮");
        AssertTrue(Math.Abs(useBtn!.X - 1105) <= 5 && Math.Abs(useBtn.Y - 410) <= 5,
            $"「使用」按钮中心应接近 (1105,410)，实际 ({useBtn.X},{useBtn.Y})");
        return Task.CompletedTask;
    }

    public static Task FishingVision_BundleTemplatesMatchAccuracyAsync()
    {
        var fishingDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VeKit", "VeKitBundle", "fishing"));
        var templates = FishingTemplates.LoadFromDirectory(fishingDir);

        // Place real again.png inside a 1600x900 dark frame and verify pyramid template match
        var againGray = templates.Again.Full;
        var frameBytes = new byte[1600 * 900 * 3];
        var ox = 980;
        var oy = 710;
        for (var y = 0; y < againGray.Height; y++)
        {
            for (var x = 0; x < againGray.Width; x++)
            {
                var g = againGray.Data[y * againGray.Width + x];
                var off = ((oy + y) * 1600 + (ox + x)) * 3;
                frameBytes[off] = g;
                frameBytes[off + 1] = g;
                frameBytes[off + 2] = g;
            }
        }

        var frame = new BgrImage(1600, 900, frameBytes);
        var score = templates.Again.MatchMaxScore(frame.ToGrayscale());
        AssertTrue(score >= 0.98f, $"嵌入真实 again.png 后模板匹配得分应 >= 0.98，实际 {score:F4}");
        AssertTrue(FishingVision.IsSettle(frame.ToGrayscale(), templates, 0.72), "IsSettle 应返回 true");
        return Task.CompletedTask;
    }

    public static Task FishingQteSolver_Synthetic4And6CharDecodeAndNoFalsePositiveAsync()
    {
        var fishingDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VeKit", "VeKitBundle", "fishing"));
        var solver = FishingQteSolver.LoadFromDirectory(fishingDir);
        var (glyphRaw, shape) = ImageMath.LoadNpyUInt8(Path.Combine(fishingDir, "glyph", "all.npy"));
        AssertEqual(8, shape[0], "all.npy 应包含 8 个字形");

        // Negative test: blank frame must NOT produce a QTE bar
        var blank = new BgrImage(1600, 900, new byte[1600 * 900 * 3]);
        var blankRes = solver.Solve(blank);
        AssertEqual(false, blankRes.BarSeen, "空白画面不应误报 QTE");

        // Synthetic 4-char QTE: 风 风 右 上 (indices 4, 4, 1, 2) with spacing 120
        solver.Reset();
        var frame4 = BuildSyntheticQteFrame(glyphRaw, [4, 4, 1, 2], spacing: 120);
        var res4 = solver.Solve(frame4);
        AssertEqual(true, res4.BarSeen, "4 字合成 QTE 应识别到提示条");
        AssertEqual("风风右上", string.Concat(res4.Sequence), "4 字相邻同字序列应精准识别");
        AssertTrue(res4.Confidence >= FishingQteSolver.MinConf, $"4 字置信度应 >= 0.05，实际 {res4.Confidence:F3}");

        // Synthetic 6-char QTE: 左 火 电 雷 下 风 (indices 0, 5, 6, 7, 3, 4) with spacing 110
        solver.Reset();
        var frame6 = BuildSyntheticQteFrame(glyphRaw, [0, 5, 6, 7, 3, 4], spacing: 110);
        var res6 = solver.Solve(frame6);
        AssertEqual(true, res6.BarSeen, "6 字合成 QTE 应识别到提示条");
        AssertEqual("左火电雷下风", string.Concat(res6.Sequence), "6 字多字序列应精准识别");
        AssertEqual(6, res6.Points.Count, "6 字应映射 6 个按键坐标");
        return Task.CompletedTask;
    }

    public static async Task TaskBatchRunner_FishingTaskDispatchWithoutMaaSessionAsync()
    {
        var dispatcher = new ImmediateDispatcherService();
        using var logService = new LogService(dispatcher, new NullLogStorageService());
        var fakeSession = new FakeMaaTaskSession();
        var factory = new CountingMaaTaskSessionFactory(fakeSession);
        var fakeFishing = new FakeFishingBotService();
        var runner = new TaskBatchRunner(logService, dispatcher, factory, fakeFishing);

        var fishingTask = new TaskItem { Name = "阿超钓鱼", PipelineEntry = AppConstants.FishingEntry, IsSelected = true };
        using var controller = new FakeDeviceController();

        await runner.RunBatchAsync(controller, "fake-bundle", [fishingTask]);

        AssertEqual(0, factory.CreateCount, "仅运行钓鱼任务时不应创建 MAA Pipeline Session");
        AssertEqual(1, fakeFishing.RunCount, "应调用 IFishingBotService 执行钓鱼任务");
        AssertEqual(TaskRunStatus.Completed, fishingTask.LatestExecution.Status, "钓鱼任务应标记 Completed");
        AssertEqual(100d, fishingTask.LatestExecution.Progress, "钓鱼任务完成后进度应为 100");
    }

    public static async Task FishingBotService_EndToEndSingleCycleSimulationAsync()
    {
        using var scope = new TempDirScope();
        var dispatcher = new ImmediateDispatcherService();
        using var logService = new LogService(dispatcher, new NullLogStorageService());
        var pathProvider = new VeKitPathProvider(scope.RootPath);
        var settingsService = new JsonSettingsService(pathProvider, NullLogger<JsonSettingsService>.Instance);
        var botService = new FishingBotService(settingsService, logService);

        var fishingDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VeKit", "VeKitBundle", "fishing"));
        var templates = FishingTemplates.LoadFromDirectory(fishingDir);

        var idleFrame = EmbedTemplateOnDarkFrame(templates.Cast.Full, 1240, 610);
        var battleFrame = BuildBattleBarFrame(fillX: 1000);
        var settleFrame = EmbedTemplateOnDarkFrame(templates.Again.Full, 980, 710);

        using var fakeAdapter = new ScriptedFishingDeviceAdapter(idleFrame, battleFrame, settleFrame);
        var fastSettings = new FishingSettings
        {
            TargetCycles = 1,
            CastToLiftMs = 500,
            LiftToHoldMs = 10,
            HoldMs = 100,
            AdjustEveryMs = 150,
            CastVerifyMs = 200,
            SettleTimeoutSeconds = 5.0,
            SwingPeriodMs = 80,
            ReelSwipeMs = 80,
            ClickPerSec = 5.0,
            ClickMs = 20,
            SwingMs = 30,
        };

        var lastProgress = 0;
        var ok = await botService.RunWithAdapterAsync(
            fakeAdapter,
            fishingDir,
            fastSettings,
            onProgress: p => lastProgress = p);

        AssertEqual(true, ok, "完整模拟单轮钓鱼应成功返回 true");
        AssertTrue(fakeAdapter.SwipeCount >= 2, $"应包含抛竿上滑与摆杆/收线上滑，实际 {fakeAdapter.SwipeCount}");
        AssertTrue(fakeAdapter.HoldCount == 1, $"应执行 1 次开局长按收线，实际 {fakeAdapter.HoldCount}");
        AssertTrue(fakeAdapter.TapCount >= 4, $"应包含提竿连点与再钓一次点击，实际 {fakeAdapter.TapCount}");
        AssertTrue(lastProgress >= 99, $"完成后进度应推进至 99%+，实际 {lastProgress}");
    }

    public static async Task FishingBotService_HighTensionHysteresisPreventsBurstAsync()
    {
        using var scope = new TempDirScope();
        var dispatcher = new ImmediateDispatcherService();
        using var logService = new LogService(dispatcher, new NullLogStorageService());
        var pathProvider = new VeKitPathProvider(scope.RootPath);
        var settingsService = new JsonSettingsService(pathProvider, NullLogger<JsonSettingsService>.Instance);
        var botService = new FishingBotService(settingsService, logService);

        var fishingDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VeKit", "VeKitBundle", "fishing"));
        var templates = FishingTemplates.LoadFromDirectory(fishingDir);

        var idleFrame = EmbedTemplateOnDarkFrame(templates.Cast.Full, 1240, 610);
        var settleFrame = EmbedTemplateOnDarkFrame(templates.Again.Full, 980, 710);
        // Simulate high initial overshoot (1040 -> compensated 1060), then lingering high tension (1071, 1065, 1055)
        // followed by drop below release line (980) before settle.
        BgrImage[] battleSequence =
        [
            BuildBattleBarFrame(fillX: 1040), // immediate post-hold frame -> compensated 1060 >= HighPx
            BuildBattleBarFrame(fillX: 1071), // still critical -> must remain paused (no reel tap/swipe)
            BuildBattleBarFrame(fillX: 1065), // still high -> must remain paused
            BuildBattleBarFrame(fillX: 1055), // still above releasePx -> must remain paused
            BuildBattleBarFrame(fillX: 980),  // dropped below releasePx -> allowed to resume reel
            BuildBattleBarFrame(fillX: 980),
            settleFrame,
        ];

        using var fakeAdapter = new HighTensionFishingDeviceAdapter(idleFrame, battleSequence, settleFrame);
        var settings = new FishingSettings
        {
            TargetCycles = 1,
            CastToLiftMs = 500,
            LiftToHoldMs = 10,
            HoldMs = 100,
            AdjustEveryMs = 150,
            CastVerifyMs = 200,
            SettleTimeoutSeconds = 5.0,
            SwingPeriodMs = 80,
            ReelSwipeMs = 80,
            ClickPerSec = 5.0,
            ClickMs = 20,
            SwingMs = 30,
            HighPx = 1025,
            LowPx = 950,
            PauseSeconds = 0.2,
            PauseCooldownSeconds = 3.0, // even with long cooldown, hysteresis must hold until <= releasePx
        };

        var ok = await botService.RunWithAdapterAsync(fakeAdapter, fishingDir, settings);
        AssertEqual(true, ok, "高压滞回防爆线模拟应正常完成");
        AssertEqual(0, fakeAdapter.ReelActionsWhileHigh, "张力未回落至安全线前不应执行任何右侧收线点击或上滑");
        AssertTrue(fakeAdapter.SwingActionsWhileHigh >= 1, $"降压停手期间左侧摆杆应继续运行，实际 {fakeAdapter.SwingActionsWhileHigh}");
        AssertTrue(fakeAdapter.ReelActionsAfterRelief >= 1, $"张力回落至 980 后应恢复收线点击，实际 {fakeAdapter.ReelActionsAfterRelief}");
    }

    private static BgrImage EmbedTemplateOnDarkFrame(GrayImage tpl, int ox, int oy)
    {
        var buf = new byte[1600 * 900 * 3];
        for (var y = 0; y < tpl.Height; y++)
        {
            for (var x = 0; x < tpl.Width; x++)
            {
                var g = tpl.Data[y * tpl.Width + x];
                var off = ((oy + y) * 1600 + (ox + x)) * 3;
                buf[off] = g;
                buf[off + 1] = g;
                buf[off + 2] = g;
            }
        }
        return new BgrImage(1600, 900, buf);
    }

    private static BgrImage BuildBattleBarFrame(int fillX)
    {
        var buf = new byte[1600 * 900 * 3];
        for (var y = 78; y < 98; y++)
        {
            for (var x = 460; x <= fillX; x++)
            {
                var off = (y * 1600 + x) * 3;
                buf[off] = 20;
                buf[off + 1] = 200;
                buf[off + 2] = 240;
            }
        }
        return new BgrImage(1600, 900, buf);
    }

    private static void FillBgrRect(byte[] buf, int imgW, int x0, int y0, int w, int h, byte b, byte g, byte r)
    {
        for (var y = y0; y < y0 + h; y++)
        {
            for (var x = x0; x < x0 + w; x++)
            {
                var off = (y * imgW + x) * 3;
                buf[off] = b;
                buf[off + 1] = g;
                buf[off + 2] = r;
            }
        }
    }

    private static BgrImage BuildSyntheticQteFrame(byte[] glyphRaw, int[] keyIndices, int spacing)
    {
        const int w = 1600;
        const int h = 900;
        var buf = new byte[w * h * 3];
        // Dark-ish background
        Array.Fill(buf, (byte)32);

        var n = keyIndices.Length;
        var half = (n - 1) * 0.5;
        const int cy = FishingQteSolver.BarY;
        const int radius = 50;

        for (var i = 0; i < n; i++)
        {
            var cx = (int)Math.Round(FishingQteSolver.GridCenter + (i - half) * spacing);
            // Draw filled circle button with bright border
            for (var dy = -radius - 2; dy <= radius + 2; dy++)
            {
                for (var dx = -radius - 2; dx <= radius + 2; dx++)
                {
                    var dist2 = dx * dx + dy * dy;
                    var px = cx + dx;
                    var py = cy + dy;
                    if (px < 0 || px >= w || py < 0 || py >= h) continue;
                    var off = (py * w + px) * 3;
                    if (dist2 <= (radius - 3) * (radius - 3))
                    {
                        // Interior (alternate grey vs gold button tint to test color invariance)
                        if (i % 2 == 1) { buf[off] = 55; buf[off + 1] = 110; buf[off + 2] = 140; }
                        else { buf[off] = 75; buf[off + 1] = 75; buf[off + 2] = 75; }
                    }
                    else if (dist2 <= radius * radius)
                    {
                        buf[off] = 220; buf[off + 1] = 230; buf[off + 2] = 240;
                    }
                }
            }

            // Blit 32x32 glyph centered inside button (scaled to 44x44)
            var glyphIdx = keyIndices[i];
            var gOff = glyphIdx * 1024;
            const int drawSize = 44;
            for (var gy = 0; gy < drawSize; gy++)
            {
                var sy = gy * 32 / drawSize;
                for (var gx = 0; gx < drawSize; gx++)
                {
                    var sx = gx * 32 / drawSize;
                    if (glyphRaw[gOff + sy * 32 + sx] > 127)
                    {
                        var px = cx - drawSize / 2 + gx;
                        var py = cy - drawSize / 2 + gy;
                        var off = (py * w + px) * 3;
                        buf[off] = 245;
                        buf[off + 1] = 245;
                        buf[off + 2] = 250;
                    }
                }
            }
        }

        return new BgrImage(w, h, buf);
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

    private sealed class CountingMaaTaskSessionFactory : IMaaTaskSessionFactory
    {
        private readonly IMaaTaskSession _session;
        public int CreateCount { get; private set; }
        public CountingMaaTaskSessionFactory(IMaaTaskSession session) => _session = session;
        public Task<IMaaTaskSession> CreateAsync(IDeviceController controller, string bundlePath)
        {
            CreateCount++;
            return Task.FromResult(_session);
        }
    }

    private sealed class FakeFishingBotService : IFishingBotService
    {
        public int RunCount { get; private set; }

        public Task<bool> RunAsync(
            IDeviceController controller,
            string bundlePath,
            Action<int>? onProgress = null,
            Action<string>? onStatus = null,
            CancellationToken ct = default)
        {
            RunCount++;
            onStatus?.Invoke("阿超钓鱼：第 1/1 轮");
            onProgress?.Invoke(50);
            return Task.FromResult(true);
        }
    }

    private sealed class ScriptedFishingDeviceAdapter : IFishingDeviceAdapter
    {
        private readonly BgrImage _idle;
        private readonly BgrImage _battle;
        private readonly BgrImage _settle;
        private int _phase; // 0=idle, 1=casted/battle, 2=holding->reel, 3=settle
        private int _battleShots;

        public int SourceWidth => 1280;
        public int SourceHeight => 720;
        public int TapCount { get; private set; }
        public int HoldCount { get; private set; }
        public int SwipeCount { get; private set; }

        public ScriptedFishingDeviceAdapter(BgrImage idle, BgrImage battle, BgrImage settle)
        {
            _idle = idle;
            _battle = battle;
            _settle = settle;
        }

        public Task<BgrImage> CaptureReferenceFrameAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_phase == 0)
                return Task.FromResult(_idle);
            if (_phase == 1)
                return Task.FromResult(_battle);
            if (_phase == 2)
            {
                var n = Interlocked.Increment(ref _battleShots);
                return Task.FromResult(n >= 3 ? _settle : _battle);
            }
            return Task.FromResult(_settle);
        }

        public Task TapAsync(int refX, int refY, int holdMs = 50, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            TapCount++;
            return Task.CompletedTask;
        }

        public Task HoldAsync(int refX, int refY, int holdMs, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            HoldCount++;
            _phase = 2;
            return Task.CompletedTask;
        }

        public Task SwipeAsync(int refX1, int refY1, int refX2, int refY2, int durationMs, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            SwipeCount++;
            if (_phase == 0)
                _phase = 1;
            return Task.CompletedTask;
        }

        public Task KeepScreenAwakeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public void Dispose() { }
    }

    private sealed class HighTensionFishingDeviceAdapter : IFishingDeviceAdapter
    {
        private readonly BgrImage _idle;
        private readonly BgrImage[] _battleSequence;
        private readonly BgrImage _settle;
        private int _phase; // 0=idle, 1=casted/pre-hold, 2=post-hold/reel
        private int _seqIdx;
        private volatile bool _currentlyHigh;
        private volatile bool _relieved;

        public int SourceWidth => 1280;
        public int SourceHeight => 720;
        public int ReelActionsWhileHigh => Volatile.Read(ref _reelActionsWhileHigh);
        public int SwingActionsWhileHigh => Volatile.Read(ref _swingActionsWhileHigh);
        public int ReelActionsAfterRelief => Volatile.Read(ref _reelActionsAfterRelief);

        private int _reelActionsWhileHigh;
        private int _swingActionsWhileHigh;
        private int _reelActionsAfterRelief;

        public HighTensionFishingDeviceAdapter(BgrImage idle, BgrImage[] battleSequence, BgrImage settle)
        {
            _idle = idle;
            _battleSequence = battleSequence;
            _settle = settle;
        }

        public Task<BgrImage> CaptureReferenceFrameAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_phase == 0)
                return Task.FromResult(_idle);
            if (_phase == 1)
                return Task.FromResult(_battleSequence[0]);

            var idx = Interlocked.Increment(ref _seqIdx) - 1;
            if (idx < _battleSequence.Length)
            {
                if (idx <= 3)
                {
                    _currentlyHigh = true;
                }
                else if (idx == 4 || idx == 5)
                {
                    _currentlyHigh = false;
                    _relieved = true;
                }
                else
                {
                    _currentlyHigh = false;
                }
                return Task.FromResult(_battleSequence[idx]);
            }

            _currentlyHigh = false;
            return Task.FromResult(_settle);
        }

        public Task TapAsync(int refX, int refY, int holdMs = 50, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_phase == 2 && refX >= 1300) // right-side reel button
            {
                if (_currentlyHigh)
                    Interlocked.Increment(ref _reelActionsWhileHigh);
                else if (_relieved)
                    Interlocked.Increment(ref _reelActionsAfterRelief);
            }
            return Task.CompletedTask;
        }

        public Task HoldAsync(int refX, int refY, int holdMs, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _phase = 2;
            return Task.CompletedTask;
        }

        public Task SwipeAsync(int refX1, int refY1, int refX2, int refY2, int durationMs, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_phase == 0)
            {
                _phase = 1;
                return Task.CompletedTask;
            }

            if (_phase == 2)
            {
                if (refX1 < 500)
                {
                    if (_currentlyHigh)
                        Interlocked.Increment(ref _swingActionsWhileHigh);
                }
                else if (refX1 >= 1300)
                {
                    if (_currentlyHigh)
                        Interlocked.Increment(ref _reelActionsWhileHigh);
                    else if (_relieved)
                        Interlocked.Increment(ref _reelActionsAfterRelief);
                }
            }
            return Task.CompletedTask;
        }

        public Task KeepScreenAwakeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public void Dispose() { }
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
