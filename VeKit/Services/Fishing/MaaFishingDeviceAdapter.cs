using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MaaFramework.Binding;
using MaaFramework.Binding.Buffers;

namespace VeKit.Services.Fishing
{
    public sealed class MaaFishingDeviceAdapter : IFishingDeviceAdapter
    {
        private const int Cv8UC3 = 16;
        private const int Cv8UC4 = 24;
        private const double ExpectedAspectRatio = 16.0 / 9.0;
        private const double AspectRatioTolerance = 0.12;

        private readonly MaaAdbController _controller;
        private readonly MaaImageBuffer _imageBuffer = new();
        private readonly SemaphoreSlim _captureGate = new(1, 1);
        private int _coordWidth = FishingVision.ReferenceWidth;
        private int _coordHeight = FishingVision.ReferenceHeight;
        private bool _hasCoordSpace;
        private bool _disposed;

        public int SourceWidth => Volatile.Read(ref _coordWidth);
        public int SourceHeight => Volatile.Read(ref _coordHeight);

        public MaaFishingDeviceAdapter(MaaAdbController controller)
        {
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        }

        public async Task<BgrImage> CaptureReferenceFrameAsync(CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();

            await _captureGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                return await Task.Run(() => CaptureReferenceFrameCore(ct), ct).ConfigureAwait(false);
            }
            finally
            {
                _captureGate.Release();
            }
        }

        private BgrImage CaptureReferenceFrameCore(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            WaitJob(_controller.Screencap(), "截图");
            ct.ThrowIfCancellationRequested();

            if (!_controller.GetCachedImage(_imageBuffer) || _imageBuffer.IsEmpty)
                throw new InvalidOperationException("获取模拟器截图缓冲失败。");

            var rawFrame = ExtractBgrImage(_imageBuffer);
            if (rawFrame.Width <= rawFrame.Height)
            {
                throw new InvalidOperationException(
                    $"当前画面为竖屏 {rawFrame.Width}×{rawFrame.Height}，请保持游戏处于 16:9 横屏钓鱼界面。");
            }

            var aspect = (double)rawFrame.Width / rawFrame.Height;
            if (Math.Abs(aspect - ExpectedAspectRatio) > AspectRatioTolerance)
            {
                throw new InvalidOperationException(
                    $"当前画面比例异常（{rawFrame.Width}×{rawFrame.Height}），请将模拟器设置为 16:9 横屏分辨率（如 1280×720 或 1600×900）。");
            }

            Volatile.Write(ref _coordWidth, rawFrame.Width);
            Volatile.Write(ref _coordHeight, rawFrame.Height);
            _hasCoordSpace = true;

            return rawFrame.Width == FishingVision.ReferenceWidth && rawFrame.Height == FishingVision.ReferenceHeight
                ? rawFrame
                : rawFrame.ResizeBilinear(FishingVision.ReferenceWidth, FishingVision.ReferenceHeight);
        }

        public async Task TapAsync(int refX, int refY, int holdMs = 50, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();

            var (x, y) = ScalePoint(refX, refY);
            if (holdMs <= 60)
            {
                await Task.Run(() => WaitJob(_controller.Click(x, y, 0, 1), "点击"), ct).ConfigureAwait(false);
                return;
            }

            await Task.Run(() => WaitJob(_controller.TouchDown(0, x, y, 1), "按下"), ct).ConfigureAwait(false);
            try
            {
                await Task.Delay(holdMs, ct).ConfigureAwait(false);
            }
            finally
            {
                TryTouchUp();
            }
        }

        public async Task HoldAsync(int refX, int refY, int holdMs, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();

            var (x, y) = ScalePoint(refX, refY);
            if (holdMs <= 60)
            {
                await TapAsync(refX, refY, holdMs, ct).ConfigureAwait(false);
                return;
            }

            await Task.Run(() => WaitJob(_controller.TouchDown(0, x, y, 1), "长按按下"), ct).ConfigureAwait(false);
            var sw = Stopwatch.StartNew();
            try
            {
                while (sw.ElapsedMilliseconds < holdMs)
                {
                    ct.ThrowIfCancellationRequested();
                    var remaining = holdMs - (int)sw.ElapsedMilliseconds;
                    if (remaining <= 0)
                        break;

                    var sleepMs = Math.Min(100, remaining);
                    await Task.Delay(sleepMs, ct).ConfigureAwait(false);

                    if (holdMs - sw.ElapsedMilliseconds > 80)
                    {
                        try
                        {
                            await Task.Run(() => WaitJob(_controller.TouchMove(0, x, y, 1), "长按维持"), ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch
                        {
                            break;
                        }
                    }
                }
            }
            finally
            {
                TryTouchUp();
            }
        }

        public async Task SwipeAsync(int refX1, int refY1, int refX2, int refY2, int durationMs, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();

            var (x1, y1) = ScalePoint(refX1, refY1);
            var (x2, y2) = ScalePoint(refX2, refY2);
            var dur = Math.Max(10, durationMs);

            await Task.Run(() => WaitJob(_controller.Swipe(x1, y1, x2, y2, dur, 0, 1), "滑动"), ct).ConfigureAwait(false);
        }

        public async Task KeepScreenAwakeAsync(CancellationToken ct = default)
        {
            if (_disposed) return;

            var commands = new[]
            {
                "svc power stayon true",
                "settings put system screen_off_timeout 2147483647",
            };

            foreach (var cmd in commands)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    await Task.Run(() =>
                    {
                        var job = _controller.Shell(cmd, 5000);
                        try { job.Wait(); }
                        finally { if (job is IDisposable d) d.Dispose(); }
                    }, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Best effort only
                }
            }
        }

        private (int X, int Y) ScalePoint(int refX, int refY)
        {
            if (!_hasCoordSpace)
            {
                // Fallback to controller raw resolution if no frame was captured yet
                if (_controller.GetResolution(out var rw, out var rh) && rw > 0 && rh > 0)
                {
                    Volatile.Write(ref _coordWidth, rw);
                    Volatile.Write(ref _coordHeight, rh);
                    _hasCoordSpace = true;
                }
            }

            var cw = Volatile.Read(ref _coordWidth);
            var ch = Volatile.Read(ref _coordHeight);
            var x = (int)Math.Round(refX * (cw / (double)FishingVision.ReferenceWidth));
            var y = (int)Math.Round(refY * (ch / (double)FishingVision.ReferenceHeight));
            return (Math.Clamp(x, 0, Math.Max(0, cw - 1)), Math.Clamp(y, 0, Math.Max(0, ch - 1)));
        }

        private static BgrImage ExtractBgrImage(MaaImageBuffer buffer)
        {
            if (buffer.TryGetRawData(out var ptr, out var w, out var h, out var type) && ptr != IntPtr.Zero && w > 0 && h > 0)
            {
                if (type == Cv8UC3)
                {
                    var len = w * h * 3;
                    var bytes = new byte[len];
                    Marshal.Copy(ptr, bytes, 0, len);
                    return new BgrImage(w, h, bytes);
                }

                if (type == Cv8UC4)
                {
                    var srcLen = w * h * 4;
                    var bgra = new byte[srcLen];
                    Marshal.Copy(ptr, bgra, 0, srcLen);
                    var bgr = new byte[w * h * 3];
                    for (int s = 0, d = 0; s < srcLen; s += 4, d += 3)
                    {
                        bgr[d] = bgra[s];
                        bgr[d + 1] = bgra[s + 1];
                        bgr[d + 2] = bgra[s + 2];
                    }
                    return new BgrImage(w, h, bgr);
                }
            }

            if (buffer.TryGetEncodedData(out byte[]? encoded) && encoded is { Length: > 0 })
                return BgrImage.FromEncodedBytes(encoded);

            throw new InvalidOperationException("无法从 MaaImageBuffer 提取有效图像数据。");
        }

        private void TryTouchUp()
        {
            try
            {
                var job = _controller.TouchUp(0);
                try { job.Wait(); }
                finally { if (job is IDisposable d) d.Dispose(); }
            }
            catch
            {
                // Ignore release errors during shutdown/cancellation
            }
        }

        private static void WaitJob(MaaJob job, string actionName)
        {
            try
            {
                var status = job.Wait();
                if (status != MaaJobStatus.Succeeded)
                    throw new InvalidOperationException($"设备操作「{actionName}」执行失败（状态：{status}）。");
            }
            finally
            {
                if (job is IDisposable disposable)
                    disposable.Dispose();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _imageBuffer.Dispose();
            _captureGate.Dispose();
        }
    }
}
