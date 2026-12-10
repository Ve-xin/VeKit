using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MaaFramework.Binding;
using Microsoft.Extensions.Logging;
using VeKit.Models;

namespace VeKit.Services
{
    public class DeviceService : IDeviceService, IDisposable
    {
        private readonly IPathProvider _pathProvider;
        private readonly ILogger<DeviceService> _logger;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private volatile bool _toolkitInitialized;
        private int _disposed;

        public DeviceService(IPathProvider pathProvider, ILogger<DeviceService> logger)
        {
            _pathProvider = pathProvider ?? throw new ArgumentNullException(nameof(pathProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task InitializeAsync(CancellationToken ct = default)
        {
            if (_toolkitInitialized) return;

            await _initLock.WaitAsync(ct);
            try
            {
                if (_toolkitInitialized) return;
                _pathProvider.EnsureDirectory(_pathProvider.ConfigDirectory);
                await Task.Run(() => MaaToolkit.Shared.Config.InitOption(_pathProvider.ConfigDirectory), ct);
                _toolkitInitialized = true;
                _logger.LogInformation("MaaToolkit 初始化完成，配置目录：{ConfigDirectory}", _pathProvider.ConfigDirectory);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "MaaToolkit 初始化失败");
                throw;
            }
            finally
            {
                _initLock.Release();
            }
        }

        public async Task ResetInitializationStateAsync(CancellationToken ct = default)
        {
            await _initLock.WaitAsync(ct);
            try
            {
                _toolkitInitialized = false;
                _logger.LogInformation("已重置 MaaToolkit 初始化状态，下次扫描前将重新初始化配置目录");
            }
            finally
            {
                _initLock.Release();
            }
        }

        public async Task<List<EmulatorDevice>> ScanAsync(CancellationToken ct = default)
        {
            await InitializeAsync(ct);

            var devices = await MaaToolkit.Shared.AdbDevice.FindAsync().WaitAsync(ct);
            ct.ThrowIfCancellationRequested();

            return devices
                .Select(d => new EmulatorDevice
                {
                    DeviceHandle = d,
                    EmulatorName = d.Name,
                    AdbPort = ExtractPort(d.AdbSerial),
                    Resolution = "—",
                })
                .ToList();
        }

        public async Task<bool> ConnectAsync(EmulatorDevice device, TimeSpan timeout, CancellationToken ct = default)
        {
            if (device.DeviceHandle is not AdbDeviceInfo deviceInfo)
                throw new InvalidOperationException("设备信息缺失，请重新扫描。");

            ct.ThrowIfCancellationRequested();

            var (controller, resolution) = await Task.Run(async () =>
            {
                MaaAdbController? adbController = null;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    adbController = deviceInfo.ToAdbController();

                    using var timeoutCts = new CancellationTokenSource(timeout);
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
                    var startTimestamp = Stopwatch.GetTimestamp();

                    while (!adbController.IsConnected && Stopwatch.GetElapsedTime(startTimestamp) < timeout)
                    {
                        try
                        {
                            await Task.Delay(200, linkedCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                        {
                            break;
                        }

                        ct.ThrowIfCancellationRequested();
                    }

                    if (!adbController.IsConnected)
                    {
                        adbController.Dispose();
                        adbController = null;
                        return ((MaaAdbController?)null, "—");
                    }

                    var resolvedResolution = TryGetResolution(adbController);
                    ct.ThrowIfCancellationRequested();

                    var resultController = adbController;
                    adbController = null;
                    return (resultController, resolvedResolution);
                }
                catch
                {
                    adbController?.Dispose();
                    throw;
                }
            }, ct);

            if (controller is null)
                return false;

            if (ct.IsCancellationRequested)
            {
                controller.Dispose();
                ct.ThrowIfCancellationRequested();
            }

            device.Controller = new MaaDeviceController(controller);
            device.Resolution = resolution;
            return true;
        }

        public void Disconnect(EmulatorDevice device)
        {
            device.Controller?.Dispose();
            device.Controller = null;
            device.IsConnected = false;
            device.ConnectionState = DeviceConnectionState.Disconnected;
            device.ConnectionStatus = "未连接";
            device.Resolution = "—";
        }

        private string TryGetResolution(MaaAdbController? controller)
        {
            if (controller is null) return "—";

            try
            {
                if (controller.GetResolution(out int w, out int h) && w > 0 && h > 0)
                    return $"{w} × {h}";

                var job = controller.Screencap();
                try
                {
                    var status = job.Wait();
                    if (status == MaaJobStatus.Succeeded &&
                        controller.GetResolution(out w, out h) && w > 0 && h > 0)
                    {
                        return $"{w} × {h}";
                    }
                }
                finally
                {
                    if (job is IDisposable disposableJob)
                        disposableJob.Dispose();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "获取设备分辨率失败，保持占位符");
            }

            return "—";
        }

        private static string ExtractPort(string? address)
        {
            if (string.IsNullOrWhiteSpace(address)) return "—";
            var idx = address.LastIndexOf(':');
            return idx >= 0 ? address[idx..] : address;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _initLock.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}