using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VeKit.Models;

namespace VeKit.Services
{
    public interface ITaskBatchRunner
    {
        bool IsRunning { get; }
        TaskItem? ActiveTask { get; }
        IReadOnlyList<TaskExecution> LatestExecutions { get; }
        Guid LatestBatchExecutionId { get; }
        TimeSpan BatchElapsed { get; }

        event Action? StateChanged;
        event Action<Guid>? MetricsChanged;
        event Action<string>? StatusMessageChanged;

        Task RunBatchAsync(IDeviceController controller, string bundlePath, IReadOnlyList<TaskItem> selectedTasks);
        void RequestStop();
        Task<bool> CancelAndWaitAsync(TimeSpan? timeout = null);
    }
}
