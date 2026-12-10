using System;
using System.Collections.ObjectModel;
using VeKit.Models;

namespace VeKit.Services
{
    public interface ILogService : IAsyncDisposable, IDisposable
    {
        ObservableCollection<LogEntry> Logs { get; }
        ObservableCollection<LogEntry> VisibleLogs { get; }
        bool DebugLogEnabled { get; set; }

        void Log(
            string message,
            LogLevel level = LogLevel.Info,
            bool isDebug = false,
            Exception? exception = null,
            string? source = null);

        void Clear();
    }
}
