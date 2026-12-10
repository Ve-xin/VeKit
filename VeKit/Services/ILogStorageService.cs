using System;
using VeKit.Models;

namespace VeKit.Services
{
    public interface ILogStorageService : IAsyncDisposable, IDisposable
    {
        event Action<Exception>? OnWriteError;

        void Write(LogEntry entry);
    }
}
