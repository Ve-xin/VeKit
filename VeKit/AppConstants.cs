using System.Collections.Generic;

namespace VeKit
{
    public static class AppConstants
    {
        public const bool DebugLogEnabled = false;

        public const string CheckInEntry = "DailyCheckInEntry";
        public const string MonthlyCardEntry = "MonthlyCardEntry";
        public const string YuanbaoTreeEntry = "YuanbaoTreeEntry";
        public const string FishingEntry = "FishingEntry";

        public const string TaskIdle = "未执行";
        public const string TaskRunning = "执行中";
        public const string TaskDone = "已完成";
        public const string TaskFailed = "失败";
        public const string TaskCanceled = "已取消";
    }

    public sealed record TaskDefinition(string Name, string Description, string PipelineEntry, bool DefaultSelected = false);

    public static class TaskCatalog
    {
        public static IReadOnlyList<TaskDefinition> DefaultTasks { get; } =
        [
            new("日常签到", "领取每日签到奖励", AppConstants.CheckInEntry),
            new("领取月卡/周卡", "领取月卡与周卡每日奖励", AppConstants.MonthlyCardEntry),
            new("领取元宝树", "浇水并领取元宝树奖励", AppConstants.YuanbaoTreeEntry),
            new("阿超钓鱼", "自动抛竿、提竿、控力收线、QTE 斩杀与换饵（需停在钓鱼界面）", AppConstants.FishingEntry),
        ];
    }
}
