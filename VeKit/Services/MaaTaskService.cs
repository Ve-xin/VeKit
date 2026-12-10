using System;
using System.Threading;
using System.Threading.Tasks;
using MaaFramework.Binding;
using Serilog;

namespace VeKit.Services
{
    public sealed class MaaTaskService : IMaaTaskSession
    {
        private readonly MaaResource _resource;
        private readonly MaaTasker _tasker;
        private readonly CancellationTokenSource _abortCts = new();
        private readonly object _sync = new();
        private bool _disposed;

        public event Action<string, string>? OnMessage;

        public MaaTaskService(MaaAdbController controller, string bundlePath)
        {
            if (controller is null) throw new ArgumentNullException(nameof(controller));
            if (string.IsNullOrWhiteSpace(bundlePath))
                throw new ArgumentException("bundlePath 不能为空", nameof(bundlePath));

            try
            {
                _resource = new MaaResource(bundlePath);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"资源加载失败: {ex.Message}", ex);
            }

            _tasker = new MaaTasker
            {
                DisposeOptions = DisposeOptions.None,
                Resource = _resource,
                Controller = controller
            };
            try
            {
                _tasker.Callback += (_, args) =>
                {
                    try { OnMessage?.Invoke(args.Message, args.Details); }
                    catch (Exception ex)
                    {
                        Log.ForContext<MaaTaskService>().Warning(ex, "MAA 回调处理发生未捕获异常（Message={Message}）", args.Message);
                    }
                };
            }
            catch
            {
                _tasker.Dispose();
                _resource.Dispose();
                throw;
            }
        }

        public static Task<MaaTaskService> CreateAsync(
            MaaAdbController controller, string bundlePath)
            => Task.Run(() => new MaaTaskService(controller, bundlePath));

        public async Task<bool> RunAsync(string entry, CancellationToken externalCt = default)
        {
            if (entry is null) throw new ArgumentNullException(nameof(entry));

            CancellationTokenSource linked;
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(MaaTaskService));
                linked = CancellationTokenSource.CreateLinkedTokenSource(
                    externalCt, _abortCts.Token);
            }

            using (linked)
            using (linked.Token.Register(() =>
            {
                try { _tasker.Stop(); }
                catch (ObjectDisposedException) { }
                catch (Exception ex)
                {
                    Log.ForContext<MaaTaskService>().Debug(ex, "取消令牌回调执行 _tasker.Stop() 失败");
                }
            }))
            {
                var job = _tasker.AppendTask(entry, "{}");
                if (job is null)
                    throw new InvalidOperationException($"提交任务失败：{entry}");

                try
                {
                    var status = await Task.Run(() => job.Wait()).ConfigureAwait(false);
                    return status == MaaJobStatus.Succeeded;
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                finally
                {
                    if (job is IDisposable dj) dj.Dispose();
                }
            }
        }

        public void Abort()
        {
            try { _tasker.Stop(); }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Log.ForContext<MaaTaskService>().Warning(ex, "中止 MAA 任务执行 _tasker.Stop() 失败");
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
            }

            try { _abortCts.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Log.ForContext<MaaTaskService>().Debug(ex, "释放 MaaTaskService 时取消 _abortCts 失败");
            }

            try { _tasker.Stop(); }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Log.ForContext<MaaTaskService>().Debug(ex, "释放 MaaTaskService 时停止 _tasker 失败");
            }

            try { _tasker.Dispose(); }
            catch (Exception ex)
            {
                Log.ForContext<MaaTaskService>().Warning(ex, "释放 _tasker 失败");
            }

            try { _resource.Dispose(); }
            catch (Exception ex)
            {
                Log.ForContext<MaaTaskService>().Warning(ex, "释放 _resource 失败");
            }

            _abortCts.Dispose();
        }
    }
}