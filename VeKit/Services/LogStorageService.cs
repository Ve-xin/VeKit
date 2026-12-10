using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using VeKit.Models;

namespace VeKit.Services
{
    public sealed class LogStorageService : ILogStorageService
    {
        private const long MaxFileSizeBytes = 10 * 1024 * 1024;
        private static readonly TimeSpan RetainedFileTimeLimit = TimeSpan.FromDays(7);

        private readonly string _logDirectory;
        private readonly object _initSync = new();
        private readonly bool _ownsLogger;
        private ILogger? _logger;
        private int _disposed;

        public event Action<Exception>? OnWriteError;

        public LogStorageService(ILogger? sharedLogger = null, string? logDirectory = null)
        {
            _logger = sharedLogger;
            _ownsLogger = sharedLogger is null;
            _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
                ? VeKitPaths.LogsDirectory
                : logDirectory;
        }

        public static Logger CreateSharedFileLogger(string? logDirectory = null)
        {
            var directory = string.IsNullOrWhiteSpace(logDirectory)
                ? VeKitPaths.LogsDirectory
                : logDirectory;
            VeKitPaths.EnsureDirectory(directory);
            var logFilePattern = Path.Combine(directory, "vekit-.jsonl");

            return new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .WriteTo.Async(
                    a => a.File(
                        formatter: new StructuredJsonLineFormatter(),
                        path: logFilePattern,
                        rollingInterval: RollingInterval.Day,
                        rollOnFileSizeLimit: true,
                        fileSizeLimitBytes: MaxFileSizeBytes,
                        retainedFileCountLimit: null,
                        retainedFileTimeLimit: RetainedFileTimeLimit,
                        encoding: Encoding.UTF8,
                        shared: false,
                        buffered: true,
                        flushToDiskInterval: TimeSpan.FromSeconds(2)),
                    bufferSize: 4096,
                    blockWhenFull: false)
                .CreateLogger();
        }

        public void Write(LogEntry entry)
        {
            if (entry is null) throw new ArgumentNullException(nameof(entry));
            if (Volatile.Read(ref _disposed) != 0) return;

            try
            {
                var logger = EnsureLogger();
                var enriched = logger
                    .ForContext("SourceContext", string.IsNullOrWhiteSpace(entry.Source) ? "VeKit" : entry.Source)
                    .ForContext("AppLevel", entry.Level.ToString())
                    .ForContext("IsDebug", entry.IsDebug);

                if (!string.IsNullOrWhiteSpace(entry.Exception))
                    enriched = enriched.ForContext("ExceptionText", entry.Exception);

                enriched.Write(MapLogLevel(entry), "{MessageText:l}", entry.Message);
            }
            catch (Exception ex)
            {
                NotifyWriteError(ex);
            }
        }

        private ILogger EnsureLogger()
        {
            var current = Volatile.Read(ref _logger);
            if (current is not null)
                return current;

            lock (_initSync)
            {
                _logger ??= CreateSharedFileLogger(_logDirectory);
                return _logger;
            }
        }

        private static LogEventLevel MapLogLevel(LogEntry entry)
        {
            if (entry.IsDebug)
                return LogEventLevel.Debug;

            return entry.Level switch
            {
                LogLevel.Error => LogEventLevel.Error,
                LogLevel.Warning => LogEventLevel.Warning,
                _ => LogEventLevel.Information,
            };
        }

        private void NotifyWriteError(Exception ex)
        {
            try { OnWriteError?.Invoke(ex); }
            catch { }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            var logger = Interlocked.Exchange(ref _logger, null);
            if (!_ownsLogger || logger is null)
                return;

            if (logger is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (logger is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        public void Dispose()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            try
            {
                Task.Run(() => DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }
        }
    }
}
