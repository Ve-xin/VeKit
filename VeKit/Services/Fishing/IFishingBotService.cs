using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeKit.Services.Fishing
{
    public interface IFishingBotService
    {
        Task<bool> RunAsync(
            IDeviceController controller,
            string bundlePath,
            Action<int>? onProgress = null,
            Action<string>? onStatus = null,
            CancellationToken ct = default);
    }
}
