using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeKit.Services.Fishing
{
    public interface IFishingDeviceAdapter : IDisposable
    {
        int SourceWidth { get; }
        int SourceHeight { get; }

        /// <summary>
        /// Captures a frame and normalizes it to 1600x900 BGR24 reference space.
        /// </summary>
        Task<BgrImage> CaptureReferenceFrameAsync(CancellationToken ct = default);

        /// <summary>
        /// Taps a point specified in 1600x900 reference coordinates.
        /// </summary>
        Task TapAsync(int refX, int refY, int holdMs = 50, CancellationToken ct = default);

        /// <summary>
        /// Performs a continuous press-and-hold (TouchDown -> periodic TouchMove -> TouchUp) at 1600x900 reference coordinates.
        /// </summary>
        Task HoldAsync(int refX, int refY, int holdMs, CancellationToken ct = default);

        /// <summary>
        /// Swipes between two points specified in 1600x900 reference coordinates.
        /// </summary>
        Task SwipeAsync(int refX1, int refY1, int refX2, int refY2, int durationMs, CancellationToken ct = default);

        /// <summary>
        /// Best-effort keep-screen-awake command for long unattended fishing sessions.
        /// </summary>
        Task KeepScreenAwakeAsync(CancellationToken ct = default);
    }
}
