using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace VeKit.Tests;

internal static class Program
{
    public static async Task<int> Main()
    {
        var tests = new (string Name, Func<Task> Run)[]
        {
            ("JsonSettingsService: 原子保存/读取与协议版本兼容", CoreTests.JsonSettingsService_SaveLoadAndAgreementVersionAsync),
            ("JsonSettingsService: 损坏配置自动备份并回退默认", CoreTests.JsonSettingsService_CorruptBackupFallbackAsync),
            ("DiagnosticBundleService: 全量日志脱敏（普通/JSON转义/斜杠路径）", CoreTests.DiagnosticBundleService_RedactsUserProfileAcrossAllLogsAsync),
            ("TaskExecution: 进度单调钳制与终态不可覆写", CoreTests.TaskExecution_MonotonicProgressAndTerminalGuardAsync),
            ("TaskBatchRunner: 完整批次执行、渐进进度、防重入与滞后回调过滤", CoreTests.TaskBatchRunner_BatchLifecycleAndProgressAsync),
            ("TaskBatchRunner: 中止取消与超时停止返回真实状态", CoreTests.TaskBatchRunner_CancelAndStopAsync),
            ("LogService: 批量刷新、容量裁剪、动态调试过滤与同步释放无死锁", CoreTests.LogService_BatchFlushTrimDebugAndNoDeadlockDisposeAsync),
            ("HomePageViewModel: 单活跃设备约束与 CleanupAsync 幂等性", CoreTests.HomePageViewModel_SingleActiveDeviceAndIdempotentCleanupAsync),
            ("AppStatus: 纯枚举状态与属性通知", CoreTests.AppStatus_EnumStateAndNotificationsAsync),
            ("VeKitPathProvider: 模板同步快速跳过与变更更新", CoreTests.VeKitPathProvider_TemplateSyncFastPathAndUpdateAsync),
            ("VeKitBundle: Pipeline JSON 语法与核心模板完整性校验", CoreTests.VeKitBundle_PipelinesValidJsonAndCoreTemplatesExistAsync),
            ("FishingSettings: 参数解析、边界钳制与 JSON 持久化", CoreTests.FishingSettings_PersistenceParseAndNormalizeAsync),
            ("FishingVision: 力度条读数、补偿门限与鱼饵面板按钮定位", CoreTests.FishingVision_BarStateCreamRatioAndUseButtonAsync),
            ("FishingVision: 真实模板金字塔匹配精度验证", CoreTests.FishingVision_BundleTemplatesMatchAccuracyAsync),
            ("FishingQteSolver: 4字/6字合成 QTE 解码与空白帧防误报", CoreTests.FishingQteSolver_Synthetic4And6CharDecodeAndNoFalsePositiveAsync),
            ("TaskBatchRunner: 钓鱼任务直连分发且不加载 MAA Pipeline", CoreTests.TaskBatchRunner_FishingTaskDispatchWithoutMaaSessionAsync),
            ("FishingBotService: 单轮完整状态机模拟（抛竿→提竿→长按→收线→结算）", CoreTests.FishingBotService_EndToEndSingleCycleSimulationAsync),
            ("FishingBotService: 高压滞回防爆线（开局超标立即降压且未回落不复工）", CoreTests.FishingBotService_HighTensionHysteresisPreventsBurstAsync),
        };

        var passed = 0;
        var failed = new List<(string Name, Exception Error)>();
        var totalSw = Stopwatch.StartNew();

        foreach (var (name, run) in tests)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await run();
                sw.Stop();
                passed++;
                Console.WriteLine($"[PASS] {name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                sw.Stop();
                failed.Add((name, ex));
                Console.WriteLine($"[FAIL] {name} ({sw.ElapsedMilliseconds} ms)");
                Console.WriteLine($"       {ex.GetType().Name}: {ex.Message}");
            }
        }

        totalSw.Stop();
        Console.WriteLine();
        Console.WriteLine($"测试完成：通过 {passed}/{tests.Length}，失败 {failed.Count}，总耗时 {totalSw.ElapsedMilliseconds} ms");
        return failed.Count == 0 ? 0 : 1;
    }
}
