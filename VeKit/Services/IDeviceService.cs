using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeKit.Models;

namespace VeKit.Services
{
    public interface IDeviceService
    {
        Task InitializeAsync(CancellationToken ct = default);
        Task ResetInitializationStateAsync(CancellationToken ct = default);
        Task<List<EmulatorDevice>> ScanAsync(CancellationToken ct = default);
        Task<bool> ConnectAsync(EmulatorDevice device, TimeSpan timeout, CancellationToken ct = default);
        void Disconnect(EmulatorDevice device);
    }
}
