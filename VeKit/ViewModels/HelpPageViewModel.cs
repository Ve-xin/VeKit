using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VeKit.ViewModels
{
    public sealed class HelpStep
    {
        public string Index { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
    }

    public sealed partial class HelpPageViewModel : ObservableObject
    {
        public IReadOnlyList<HelpStep> Steps { get; } =
        [
            new()
            {
                Index = "1",
                Title = "完成首次准备与游戏就位",
                Description = "首次启动 VeKit 时会自动初始化本地数据与模板目录，请阅读并按提示输入确认文本接受免责协议。随后启动目标模拟器并开启 ADB 调试，进入游戏并停留在游戏主界面（建议模拟器分辨率设为 1280×720）。",
            },
            new()
            {
                Index = "2",
                Title = "扫描并手动连接模拟器",
                Description = "在「主页」点击「重新扫描」查找运行中的模拟器实例。识别仅列出候选设备，不会自动建立连接；请确认目标实例后点击对应行的「连接」，连接成功后会显示设备分辨率并同步更新底栏已连接设备数。",
            },
            new()
            {
                Index = "3",
                Title = "勾选需要执行的自动化任务",
                Description = "在「自动化任务」卡片中按需勾选步骤（当前支持「日常签到」「领取月卡/周卡」「领取元宝树」），也可用「全选」一键切换。系统会按列表顺序依次执行所选任务。",
            },
            new()
            {
                Index = "4",
                Title = "执行、监控与安全中止任务",
                Description = "确认游戏处于主界面后点击「执行选中任务」。表格与汇总栏会实时展示各任务状态、进度、耗时及整体成功/失败数；如需中途停止，可点击「停止执行」。任务运行期间为保护设备连接，暂不允许重新扫描或断开设备。",
            },
            new()
            {
                Index = "5",
                Title = "托盘挂机与外观偏好设置",
                Description = "在「设置 → 界面」可切换应用主题（跟随系统 / 浅色 / 深色）及「最小化行为」（最小化到任务栏 / 最小化到系统托盘），均切换即生效并自动保存。启用最小化到托盘后，窗口最小化将隐藏至右下角托盘图标，点击可恢复窗口，右键菜单可快捷还原或退出。",
            },
            new()
            {
                Index = "6",
                Title = "查阅实时日志与一键导出诊断包",
                Description = "底部「执行日志」区会实时输出运行记录（停留在底部时自动跟滚，向上翻看历史日志时不会强行拉回），本地日志会自动按天滚动并保留 7 天。如遇执行异常或识别失败，请前往「设置 → 日志与数据路径」点击「一键打包诊断日志（zip）」导出包含应用日志、MAA 调试日志、最近错误截图及脱敏配置的压缩包以便反馈排查。",
            },
        ];
    }
}
