using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using VeKit.Models;

namespace VeKit.Services
{
    public sealed class LogService : ILogService
    {
        private const int MaxInMemoryLogs = 500;

        private readonly IDispatcherService _dispatcher;
        private readonly ILogStorageService _storage;
        private readonly ConcurrentQueue<LogEntry> _pendingUiEntries = new();
        private int _flushScheduled;
        private int _clearRequested;
        private int _disposed;
        private volatile bool _debugLogEnabled = AppConstants.DebugLogEnabled;

        public ObservableCollection<LogEntry> Logs { get; } = new();
        public ObservableCollection<LogEntry> VisibleLogs { get; } = new();

        public bool DebugLogEnabled
        {
            get => _debugLogEnabled;
            set
            {
                if (_debugLogEnabled == value) return;
                _debugLogEnabled = value;
                _dispatcher.BeginInvoke(RebuildVisibleLogs);
            }
        }

        public LogService(IDispatcherService dispatcher, ILogStorageService storage)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _storage.OnWriteError += OnStorageWriteError;
        }

        public void Log(
            string message,
            LogLevel level = LogLevel.Info,
            bool isDebug = false,
            Exception? exception = null,
            string? source = null)
        {
            var entry = new LogEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                Source = string.IsNullOrWhiteSpace(source) ? "VeKit" : source,
                Message = message,
                Level = level,
                Exception = exception?.ToString(),
                IsDebug = isDebug,
            };

            _storage.Write(entry);
            EnqueueForUi(entry);
        }

        public void Clear()
        {
            while (_pendingUiEntries.TryDequeue(out _)) { }
            Interlocked.Exchange(ref _clearRequested, 1);
            ScheduleUiFlush();
            Log("日志已清空，等待操作。", source: nameof(LogService));
        }

        private void OnStorageWriteError(Exception ex)
        {
            var errorEntry = new LogEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                Source = nameof(LogStorageService),
                Message = $"[错误] 日志存储失败：{ex.Message}",
                Level = LogLevel.Error,
                Exception = ex.ToString(),
            };
            EnqueueForUi(errorEntry);
        }

        private void EnqueueForUi(LogEntry entry)
        {
            _pendingUiEntries.Enqueue(entry);
            ScheduleUiFlush();
        }

        private void ScheduleUiFlush()
        {
            if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) != 0)
                return;

            _dispatcher.BeginInvoke(FlushPendingToUi);
        }

        private void FlushPendingToUi()
        {
            try
            {
                if (Interlocked.Exchange(ref _clearRequested, 0) != 0)
                {
                    Logs.Clear();
                    VisibleLogs.Clear();
                }

                var showDebug = _debugLogEnabled;
                while (_pendingUiEntries.TryDequeue(out var entry))
                {
                    Logs.Add(entry);
                    if (!entry.IsDebug || showDebug)
                        VisibleLogs.Add(entry);
                }

                while (Logs.Count > MaxInMemoryLogs)
                {
                    var oldest = Logs[0];
                    Logs.RemoveAt(0);
                    if (VisibleLogs.Count > 0 && ReferenceEquals(VisibleLogs[0], oldest))
                        VisibleLogs.RemoveAt(0);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _flushScheduled, 0);
                if (!_pendingUiEntries.IsEmpty || Volatile.Read(ref _clearRequested) != 0)
                    ScheduleUiFlush();
            }
        }

        private void RebuildVisibleLogs()
        {
            VisibleLogs.Clear();
            var showDebug = _debugLogEnabled;
            foreach (var entry in Logs)
            {
                if (!entry.IsDebug || showDebug)
                    VisibleLogs.Add(entry);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _storage.OnWriteError -= OnStorageWriteError;
            try
            {
                await _storage.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            Task.Run(() => DisposeAsync().AsTask()).GetAwaiter().GetResult();
        }
    }
}
