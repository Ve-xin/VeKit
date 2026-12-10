using System;
using System.Threading.Tasks;

namespace VeKit.Services
{
    public interface IAppLifecycleService
    {
        bool IsShuttingDown { get; }

        Task<bool> RequestShutdownAsync(
            int exitCode = 0,
            bool confirmIfRunningTasks = true,
            TimeSpan? shutdownTimeout = null);

        Task<bool> RequestRestartAsync(
            bool confirmIfRunningTasks = true,
            TimeSpan? shutdownTimeout = null);

        string? ConsumePendingRestartExecutablePath();
    }
}
