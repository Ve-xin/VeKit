using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeKit.Services
{
    public interface IMaaTaskSession : IDisposable
    {
        event Action<string, string>? OnMessage;

        Task<bool> RunAsync(string entry, CancellationToken externalCt = default);
        void Abort();
    }
}
