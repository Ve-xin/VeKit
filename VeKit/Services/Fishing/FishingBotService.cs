using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VeKit.Models;

namespace VeKit.Services.Fishing
{
    /// <summary>
    /// Faithful C# port of sgs-fishing-bot/tools/bot.py adapted for VeKit &amp; MaaFramework.
    /// </summary>
    public sealed class FishingBotService : IFishingBotService
    {
        private const int LiftTaps = 3;
        private const int LiftTapGapMs = 180;
        private const int ReelTotalMs = 110_000;
        private const int StartOverPx = 12;
        private const int ShotDelayLossPx = 20;
        private const double QteSameSeqCooldownSeconds = 3.5;
        private const double QteAnyCooldownSeconds = 2.0;
        private const int QteTapGapMs = 180;
        private const double QteErrLogGapSeconds = 5.0;

        private static readonly FishingPoint[] BlankClosePoints =
        [
            new(150, 450),
            new(1500, 450),
            new(800, 860),
        ];

        private readonly ISettingsService _settingsService;
        private readonly ILogService _logService;

        public FishingBotService(ISettingsService settingsService, ILogService logService)
        {
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        }

        public async Task<bool> RunAsync(
            IDeviceController controller,
            string bundlePath,
            Action<int>? onProgress = null,
            Action<string>? onStatus = null,
            CancellationToken ct = default)
        {
            if (controller is null) throw new ArgumentNullException(nameof(controller));
            if (string.IsNullOrWhiteSpace(bundlePath))
                throw new ArgumentException("bundlePath 不能为空。", nameof(bundlePath));
            if (controller is not MaaDeviceController maaController)
                throw new ArgumentException("不受支持的设备控制器类型。", nameof(controller));

            var fishingAssetsDir = Path.Combine(bundlePath, "fishing");
            var settings = (_settingsService.Load()?.Fishing ?? FishingSettings.CreateDefault()).Normalize();

            using var adapter = new MaaFishingDeviceAdapter(maaController.NativeController);
            return await RunWithAdapterAsync(adapter, fishingAssetsDir, settings, onProgress, onStatus, ct).ConfigureAwait(false);
        }

        public async Task<bool> RunWithAdapterAsync(
            IFishingDeviceAdapter adapter,
            string fishingAssetsDir,
            FishingSettings settings,
            Action<int>? onProgress = null,
            Action<string>? onStatus = null,
            CancellationToken ct = default)
        {
            if (adapter is null) throw new ArgumentNullException(nameof(adapter));
            if (string.IsNullOrWhiteSpace(fishingAssetsDir))
                throw new ArgumentException("钓鱼模板目录不能为空。", nameof(fishingAssetsDir));

            var cfg = (settings ?? FishingSettings.CreateDefault()).Normalize();
            var templates = FishingTemplates.LoadFromDirectory(fishingAssetsDir);
            var qteSolver = FishingQteSolver.LoadFromDirectory(fishingAssetsDir);

            var session = new FishingSession(adapter, templates, qteSolver, cfg, _logService, onProgress, onStatus);
            return await session.RunAsync(ct).ConfigureAwait(false);
        }

        private sealed class FishingSession
        {
            private readonly IFishingDeviceAdapter _device;
            private readonly FishingTemplates _templates;
            private readonly FishingQteSolver _qte;
            private readonly FishingSettings _cfg;
            private readonly ILogService _log;
            private readonly Action<int>? _onProgress;
            private readonly Action<string>? _onStatus;

            private int _cycles;
            private int _actions;
            private int? _lastFill;
            private long _battleStartTimestamp;
            private string? _qteLastSeq;
            private double _qteLastAt;
            private double _qteErrAt;
            private bool _qteDone;

            public FishingSession(
                IFishingDeviceAdapter device,
                FishingTemplates templates,
                FishingQteSolver qte,
                FishingSettings cfg,
                ILogService log,
                Action<int>? onProgress,
                Action<string>? onStatus)
            {
                _device = device;
                _templates = templates;
                _qte = qte;
                _cfg = cfg;
                _log = log;
                _onProgress = onProgress;
                _onStatus = onStatus;
            }

            public async Task<bool> RunAsync(CancellationToken ct)
            {
                await _device.KeepScreenAwakeAsync(ct).ConfigureAwait(false);

                LogInfo(
                    $"启动阿超钓鱼：目标 {_cfg.TargetCycles} 轮 | " +
                    $"抛竿→提竿={_cfg.CastToLiftMs}ms 提竿→长按={_cfg.LiftToHoldMs}ms " +
                    $"长按={_cfg.HoldMs}ms 读图={_cfg.AdjustEveryMs}ms 点击={_cfg.ClickPerSec:F1}/s");

                try
                {
                    var img = await CaptureAsync(ct).ConfigureAwait(false);
                    LogInfo($"画面已对齐：控制器帧 {_device.SourceWidth}×{_device.SourceHeight} → 1600×900 基准坐标系");

                    if (IsSettle(img))
                    {
                        LogInfo("启动时停在结算页 → 点击「再钓一次」，不计轮次");
                        await TapAsync(_cfg.AgainPoint, 60, ct).ConfigureAwait(false);
                        await Task.Delay(1800, ct).ConfigureAwait(false);
                        img = await CaptureAsync(ct).ConfigureAwait(false);
                    }

                    if (!IsIdle(img))
                    {
                        LogWarn("当前未检测到待机抛竿按钮，仍将按时序流程尝试执行。");
                    }

                    while (!ct.IsCancellationRequested && _cycles < _cfg.TargetCycles)
                    {
                        _onStatus?.Invoke($"阿超钓鱼：第 {_cycles + 1}/{_cfg.TargetCycles} 轮");
                        var got = await RunOneCycleAsync(ct).ConfigureAwait(false);
                        if (got)
                        {
                            _cycles++;
                            var dur = _battleStartTimestamp > 0
                                ? Stopwatch.GetElapsedTime(_battleStartTimestamp).TotalSeconds
                                : 0.0;
                            var lastFill = _lastFill ?? 0;
                            var suspectedBurst = lastFill >= _cfg.ThrLine + 90;

                            if (suspectedBurst || dur < 8.0)
                            {
                                LogWarn($"[{_cycles}/{_cfg.TargetCycles}] 疑似爆线失败（战斗 {dur:F1}s，结束前条 {lastFill}）");
                            }
                            else
                            {
                                LogSuccess($"[{_cycles}/{_cfg.TargetCycles}] 钓到鱼（战斗 {dur:F1}s，结束前条 {lastFill}）");
                            }

                            var pct = Math.Clamp((int)Math.Round(_cycles * 100.0 / _cfg.TargetCycles), 1, 99);
                            _onProgress?.Invoke(pct);
                        }
                        else
                        {
                            LogWarn("[--] 本轮未钓到（脱钩或超时）");
                        }

                        var after = await CaptureAsync(ct).ConfigureAwait(false);
                        if (IsSettle(after))
                        {
                            await TapAsync(_cfg.AgainPoint, 60, ct).ConfigureAwait(false);
                            await Task.Delay(1600, ct).ConfigureAwait(false);
                        }
                    }

                    return !ct.IsCancellationRequested;
                }
                catch (OperationCanceledException)
                {
                    LogWarn("阿超钓鱼已取消。");
                    throw;
                }
                catch (FishingAbortException ex)
                {
                    LogError($"阿超钓鱼终止：{ex.Message}");
                    return false;
                }
                finally
                {
                    LogInfo($"阿超钓鱼结束：完成 {_cycles}/{_cfg.TargetCycles} 轮，累计 {_actions} 次操作。");
                }
            }

            private async Task<bool> RunOneCycleAsync(CancellationToken ct)
            {
                _qte.Reset();
                _qteDone = false;
                _lastFill = null;

                // 1. Cast: swipe -> tap -> swipe
                var casted = false;
                var castTimestamp = Stopwatch.GetTimestamp();
                string[] attempts = ["上滑", "点击", "上滑"];

                foreach (var kind in attempts)
                {
                    castTimestamp = Stopwatch.GetTimestamp();
                    LogInfo($"  ↑ 抛竿（{kind}）");
                    if (kind == "上滑")
                        await CastSwipeAsync(ct).ConfigureAwait(false);
                    else
                        await TapAsync(_cfg.CastTapPoint, 60, ct).ConfigureAwait(false);

                    await Task.Delay(_cfg.CastVerifyMs, ct).ConfigureAwait(false);
                    var img = await CaptureAsync(ct).ConfigureAwait(false);

                    if (FishingVision.ComputeCreamRatio(img) > _cfg.PanelCreamThreshold)
                    {
                        LogInfo("  · 检测到鱼饵面板 → 切换第一个可用鱼饵后重试");
                        await CloseBaitPanelAsync(ct).ConfigureAwait(false);
                        continue;
                    }

                    if (!IsIdle(img))
                    {
                        casted = true;
                        LogInfo($"  ✓ 抛竿（{kind}）生效");
                        break;
                    }

                    LogWarn($"  ! 抛竿（{kind}）无效（按钮仍在）");
                }

                if (!casted)
                {
                    LogWarn("  ! 上滑与点击均无效 → 判定鱼饵耗尽，尝试自动换饵");
                    if (await ChangeBaitAsync(ct).ConfigureAwait(false))
                    {
                        castTimestamp = Stopwatch.GetTimestamp();
                        await CastSwipeAsync(ct).ConfigureAwait(false);
                        await Task.Delay(_cfg.CastVerifyMs, ct).ConfigureAwait(false);
                        var verifyImg = await CaptureAsync(ct).ConfigureAwait(false);
                        if (!IsIdle(verifyImg))
                        {
                            casted = true;
                            LogInfo("  ✓ 换饵后上滑抛竿生效");
                        }
                    }
                }

                if (!casted)
                    throw new FishingAbortException("抛竿失败：上滑/点击均无效且换饵未恢复（可能已无鱼饵或不在钓鱼界面）。");

                // 2. Wait for lift window (subtract verification time already spent)
                var elapsedMs = Stopwatch.GetElapsedTime(castTimestamp).TotalMilliseconds;
                var waitMs = Math.Max(0, (int)Math.Round(_cfg.CastToLiftMs - elapsedMs));
                if (waitMs > 0)
                    await Task.Delay(waitMs, ct).ConfigureAwait(false);

                LogInfo($"  ✋ 提竿（抛竿后 {_cfg.CastToLiftMs}ms，连点 {LiftTaps} 次）");
                for (var i = 0; i < LiftTaps; i++)
                {
                    await TapAsync(_cfg.LiftPoint, 50, ct).ConfigureAwait(false);
                    if (i < LiftTaps - 1)
                        await Task.Delay(LiftTapGapMs, ct).ConfigureAwait(false);
                }

                // 3. Wait for battle entry & initial hold
                if (_cfg.LiftToHoldMs > 0)
                    await Task.Delay(_cfg.LiftToHoldMs, ct).ConfigureAwait(false);

                var battleImg = await CaptureAsync(ct).ConfigureAwait(false);
                if (FishingVision.ComputeCreamRatio(battleImg) > _cfg.PanelCreamThreshold)
                {
                    LogWarn("  ! 鱼饵面板未关闭 → 跳过收线并等待结算");
                    await CloseBaitPanelAsync(ct).ConfigureAwait(false);
                    return await WaitSettleAsync(ct).ConfigureAwait(false);
                }

                var fill0 = FishingVision.AnalyzeBarState(battleImg);
                if (fill0 is null)
                {
                    for (var retry = 0; retry < 3; retry++)
                    {
                        await Task.Delay(500, ct).ConfigureAwait(false);
                        battleImg = await CaptureAsync(ct).ConfigureAwait(false);
                        fill0 = FishingVision.AnalyzeBarState(battleImg);
                        if (fill0 is not null)
                        {
                            LogInfo($"  · 提竿后延迟 {(retry + 1) * 0.5:F1}s 读到力度条 {fill0}");
                            break;
                        }
                    }
                }

                if (fill0 is null)
                {
                    LogWarn("  ! 未进入战斗（提竿失效）→ 跳过收线，等待结算");
                    return await WaitSettleAsync(ct).ConfigureAwait(false);
                }

                var targetStart = _cfg.ThrLine + StartOverPx;
                fill0 = FishingVision.AnalyzeBarState(await CaptureAsync(ct).ConfigureAwait(false));
                LogInfo($"  ⟳ 长按收线 {_cfg.HoldMs}ms 一次到位（当前条 {fill0?.ToString() ?? "无"}）");
                await HoldReelAsync(_cfg.HoldMs, ct).ConfigureAwait(false);

                var rawAfterHold = FishingVision.AnalyzeBarState(await CaptureAsync(ct).ConfigureAwait(false));
                var compensated = rawAfterHold is int raw ? raw + ShotDelayLossPx : (int?)null;
                if (compensated is not null)
                {
                    LogInfo($"  · 开局落点 {compensated}（读数 {rawAfterHold}+延迟补偿{ShotDelayLossPx}，目标 {targetStart}）");
                }

                var over = compensated is not null && compensated >= _cfg.SafeMax - 5;
                if (over)
                    LogWarn($"  ! 开局落点已接近爆线（条 {compensated}）→ 优先停手降压");
                else if (compensated is not null)
                    LogInfo($"  · 进入维持阶段，条 {compensated}");

                // 4. Reel phase
                await RunReelPhaseAsync(compensated ?? rawAfterHold, ct).ConfigureAwait(false);

                // 5. Wait for settle popup
                return await WaitSettleAsync(ct).ConfigureAwait(false);
            }

            private async Task RunReelPhaseAsync(int? initialFill, CancellationToken ct)
            {
                _battleStartTimestamp = Stopwatch.GetTimestamp();
                var sampleIntervalMs = Math.Clamp(_cfg.AdjustEveryMs, 100, 5000);
                var swingGapS = Math.Max(60, _cfg.SwingPeriodMs) / 1000.0;
                var baseReelSwipeGapS = Math.Max(60, _cfg.ReelSwipeMs) / 1000.0;

                // Hysteresis release line and critical anti-burst threshold
                var highPauseEnabled = _cfg.CompEnabled && _cfg.HighPx > _cfg.LowPx;
                var releasePx = Math.Max(_cfg.LowPx, Math.Min(_cfg.HighPx - 25, _cfg.ThrLine + 25));
                var criticalPx = Math.Min(_cfg.SafeMax - 10, Math.Max(_cfg.HighPx + 15, _cfg.SafeMax - 35));
                var softBrakeStartPx = Math.Clamp(_cfg.ThrLine + 20, _cfg.LowPx, _cfg.HighPx);

                var startNow = NowSeconds();
                var endAt = startNow + ReelTotalMs / 1000.0;

                var swingRight = false;
                var clicks = 0;
                var swings = 0;
                var adjCount = 0;
                var swipes = 0;

                var pauseUntil = 0.0;
                var lastPause = double.NegativeInfinity;
                var pressureHolding = false;
                var boostUntil = 0.0;
                var currentFill = initialFill;

                if (initialFill is int initFill)
                {
                    _lastFill = initFill;
                    if (highPauseEnabled && (initFill >= criticalPx || FishingVision.ShouldPause(initFill, _cfg.HighPx, _cfg.LowPx)))
                    {
                        pressureHolding = true;
                        pauseUntil = startNow + Math.Max(_cfg.PauseSeconds, sampleIntervalMs / 1000.0 * 2.5);
                        lastPause = startNow;
                        LogInfo($"    · 开局降压 条{initFill} → 停手直至回落≤{releasePx}");
                    }
                }

                using var visionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                VisionSnapshot? latestVision = null;
                var visionTask = Task.Run(async () =>
                {
                    while (!visionCts.IsCancellationRequested)
                    {
                        try
                        {
                            var img = await CaptureAsync(visionCts.Token).ConfigureAwait(false);
                            var fill = FishingVision.AnalyzeBarState(img);
                            Volatile.Write(ref latestVision, new VisionSnapshot(fill, img, NowSeconds()));
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch
                        {
                            // Ignore transient frame failure inside worker
                        }

                        try
                        {
                            await Task.Delay(sampleIntervalMs, visionCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }, CancellationToken.None);

                var lastConsumedTs = 0.0;
                var nextSwipe = startNow + (pressureHolding ? baseReelSwipeGapS : 0.0);
                var nextSwing = startNow;
                var nextClick = startNow;

                try
                {
                    while (NowSeconds() < endAt && !ct.IsCancellationRequested)
                    {
                        var didWork = false;

                        // Rhythm 3 (high priority): Consume latest vision frame immediately as soon as worker publishes one
                        var snap = Volatile.Read(ref latestVision);
                        if (snap is not null && snap.Timestamp > lastConsumedTs)
                        {
                            lastConsumedTs = snap.Timestamp;
                            adjCount++;
                            if (snap.Fill is int validFill)
                            {
                                _lastFill = validFill;
                                currentFill = validFill;
                            }

                            // Check settle first (even during QTE cooldown)
                            if (IsSettle(snap.Image))
                            {
                                LogInfo($"    · 战斗结束（摆杆{swings} 点击{clicks} 上滑{swipes} 微调{adjCount}）");
                                return;
                            }

                            // Check QTE sequence
                            var qteState = await TryHandleQteAsync(snap.Image, ct).ConfigureAwait(false);
                            if (qteState != QteState.None)
                            {
                                var afterQte = NowSeconds();
                                var qteCps = ComputeEffectiveClickPerSec(currentFill, afterQte < boostUntil, softBrakeStartPx);
                                nextSwing = afterQte + swingGapS;
                                nextClick = afterQte + 1.0 / Math.Max(0.2, qteCps);
                                nextSwipe = afterQte + baseReelSwipeGapS;
                                continue;
                            }

                            if (snap.Fill is not int fill)
                            {
                                if (adjCount <= 2 || adjCount % 5 == 0)
                                    LogDebug("    · 读图：力度条不可见（结算/斩杀/遮挡），跳过补偿");
                            }
                            else
                            {
                                var nowC = NowSeconds();
                                var lowBoost = _cfg.CompEnabled && _cfg.BoostCps > 0 && fill < _cfg.LowPx;
                                if (lowBoost)
                                {
                                    if (pressureHolding)
                                    {
                                        pressureHolding = false;
                                        pauseUntil = 0.0;
                                    }

                                    if (nowC >= boostUntil)
                                    {
                                        LogInfo($"    · 增压 条{fill} → 点击 {_cfg.BoostCps:F2}/s 持续 {_cfg.BoostSeconds:F1}s");
                                    }
                                    boostUntil = nowC + _cfg.BoostSeconds;
                                }
                                else if (highPauseEnabled)
                                {
                                    var isCritical = fill >= criticalPx;
                                    var isHigh = FishingVision.ShouldPause(fill, _cfg.HighPx, _cfg.LowPx);
                                    var holdWindowS = Math.Max(_cfg.PauseSeconds, sampleIntervalMs / 1000.0 * 2.5);

                                    if (pressureHolding)
                                    {
                                        if (fill <= releasePx)
                                        {
                                            pressureHolding = false;
                                            pauseUntil = 0.0;
                                            // Defer swipe by one cadence on resume to prevent immediate re-spike
                                            nextSwipe = Math.Max(nextSwipe, nowC + baseReelSwipeGapS);
                                            LogInfo($"    · 降压完成 条{fill}（≤{releasePx}）→ 恢复收线");
                                        }
                                        else
                                        {
                                            // Keep pausing until tension actually drops below releasePx (bounded by holdWindowS if bar disappears later)
                                            pauseUntil = Math.Max(pauseUntil, nowC + holdWindowS);
                                            boostUntil = 0.0;
                                            if (adjCount % 4 == 0)
                                                LogDebug($"    · 持续降压 条{fill}（等待≤{releasePx}）");
                                        }
                                    }
                                    else if (isCritical)
                                    {
                                        // Critical red zone bypasses pause cooldown to guarantee anti-burst
                                        pressureHolding = true;
                                        pauseUntil = nowC + holdWindowS;
                                        lastPause = nowC;
                                        boostUntil = 0.0;
                                        LogInfo($"    · 紧急降压 条{fill}（≥{criticalPx}）→ 停手直至回落≤{releasePx}");
                                    }
                                    else if (isHigh && nowC - lastPause >= _cfg.PauseCooldownSeconds)
                                    {
                                        pressureHolding = true;
                                        pauseUntil = nowC + holdWindowS;
                                        lastPause = nowC;
                                        boostUntil = 0.0;
                                        LogInfo($"    · 降压 条{fill} → 停手（回落≤{releasePx}恢复）");
                                    }
                                    else if (adjCount == 1 || adjCount % 4 == 0)
                                    {
                                        var effCps = ComputeEffectiveClickPerSec(fill, nowC < boostUntil, softBrakeStartPx);
                                        var effSwipe = ComputeEffectiveSwipeGapSeconds(fill, baseReelSwipeGapS, softBrakeStartPx);
                                        var swipeDesc = double.IsPositiveInfinity(effSwipe) ? "暂停" : $"{(int)Math.Round(effSwipe * 1000)}ms";
                                        LogDebug($"    · 读图{adjCount,2}：条{fill} 点击{effCps:F2}/s 上滑{swipeDesc}");
                                    }
                                }
                                else if (adjCount == 1 || adjCount % 4 == 0)
                                {
                                    LogDebug($"    · 读图{adjCount,2}：条{fill} 点击{_cfg.ClickPerSec:F2}/s 上滑{_cfg.ReelSwipeMs}ms");
                                }
                            }
                        }

                        // Rhythm 1: Swing (independent, never pauses during pressure relief)
                        if (NowSeconds() >= nextSwing)
                        {
                            await SwingAsync(swingRight, ct).ConfigureAwait(false);
                            swingRight = !swingRight;
                            swings++;
                            nextSwing = NowSeconds() + swingGapS;
                            didWork = true;
                        }

                        var now = NowSeconds();
                        if (pressureHolding && now >= pauseUntil)
                            pressureHolding = false;
                        var paused = now < pauseUntil;
                        var boosting = !paused && _cfg.CompEnabled && _cfg.BoostCps > 0 && now < boostUntil;
                        var cps = ComputeEffectiveClickPerSec(currentFill, boosting, softBrakeStartPx);
                        var effectiveSwipeGapS = ComputeEffectiveSwipeGapSeconds(currentFill, baseReelSwipeGapS, softBrakeStartPx);

                        // Rhythm 2: Main / boost / soft-braked reel click
                        if (now >= nextClick)
                        {
                            if (!paused)
                            {
                                await TapAsync(_cfg.ReelPoint, _cfg.ClickMs, ct).ConfigureAwait(false);
                                clicks++;
                                didWork = true;
                            }
                            nextClick = now + 1.0 / Math.Max(0.2, cps);
                        }

                        // Rhythm 2b: Upward reel swipe (paused during pressure relief or high-tension soft braking)
                        if (now >= nextSwipe)
                        {
                            if (!paused && !double.IsPositiveInfinity(effectiveSwipeGapS))
                            {
                                await ReelSwipeAsync(ct).ConfigureAwait(false);
                                swipes++;
                                didWork = true;
                                nextSwipe = now + effectiveSwipeGapS;
                            }
                            else
                            {
                                nextSwipe = now + baseReelSwipeGapS;
                            }
                        }

                        if (!didWork)
                        {
                            var soonest = Math.Min(nextSwing, Math.Min(nextClick, nextSwipe));
                            var sleepMs = Math.Clamp((int)((soonest - NowSeconds()) * 1000.0), 5, 25);
                            await Task.Delay(sleepMs, ct).ConfigureAwait(false);
                        }
                    }

                    LogInfo($"    · 收线到时（摆杆{swings} 点击{clicks} 上滑{swipes} 微调{adjCount}）");
                }
                finally
                {
                    visionCts.Cancel();
                    try { await visionTask.ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
            }

            private double ComputeEffectiveClickPerSec(int? fill, bool boosting, int softBrakeStartPx)
            {
                if (boosting && _cfg.BoostCps > 0)
                    return Math.Max(_cfg.ClickPerSec, _cfg.BoostCps);

                if (!_cfg.CompEnabled || fill is not int f || _cfg.HighPx <= softBrakeStartPx)
                    return _cfg.ClickPerSec;

                if (f <= softBrakeStartPx)
                    return _cfg.ClickPerSec;

                // Linearly attenuate click rate down to 55% as bar approaches HighPx
                var ratio = Math.Clamp((f - softBrakeStartPx) / (double)(_cfg.HighPx - softBrakeStartPx), 0.0, 1.0);
                var scale = 1.0 - 0.45 * ratio;
                return Math.Max(0.5, _cfg.ClickPerSec * scale);
            }

            private double ComputeEffectiveSwipeGapSeconds(int? fill, double baseGapS, int softBrakeStartPx)
            {
                if (!_cfg.CompEnabled || fill is not int f || _cfg.HighPx <= softBrakeStartPx)
                    return baseGapS;

                if (f <= softBrakeStartPx)
                    return baseGapS;

                // Pause extra upward reel swipes once tension enters upper buffer to avoid stacking +65ms pressure
                var ratio = Math.Clamp((f - softBrakeStartPx) / (double)(_cfg.HighPx - softBrakeStartPx), 0.0, 1.0);
                if (ratio >= 0.5)
                    return double.PositiveInfinity;

                return baseGapS * (1.0 + ratio * 1.5);
            }

            private async Task<QteState> TryHandleQteAsync(BgrImage img, CancellationToken ct)
            {
                QteSolveResult result;
                try
                {
                    result = _qte.Solve(img);
                }
                catch (Exception ex)
                {
                    var nowErr = NowSeconds();
                    if (nowErr - _qteErrAt > QteErrLogGapSeconds)
                    {
                        _qteErrAt = nowErr;
                        LogWarn($"    ! 斩杀识别异常：{ex.Message}");
                    }
                    return QteState.None;
                }

                if (!result.BarSeen)
                {
                    _qteDone = false;
                    return QteState.None;
                }

                if (_qteDone)
                    return QteState.Cooldown;

                if (result.Sequence.Count == 0 || result.Confidence < FishingQteSolver.MinConf)
                {
                    var nowErr = NowSeconds();
                    if (nowErr - _qteErrAt > QteErrLogGapSeconds)
                    {
                        _qteErrAt = nowErr;
                        LogDebug($"    · 斩杀置信不足（{result.Confidence:F2}），等待下一帧确认");
                    }
                    return QteState.Cooldown;
                }

                var key = string.Concat(result.Sequence);
                var now = NowSeconds();
                if (_qteLastAt > 0 && now - _qteLastAt < QteAnyCooldownSeconds)
                    return QteState.Cooldown;
                if (_qteLastAt > 0 && string.Equals(key, _qteLastSeq, StringComparison.Ordinal)
                    && now - _qteLastAt < QteSameSeqCooldownSeconds)
                {
                    return QteState.Cooldown;
                }

                _qteLastSeq = key;
                _qteLastAt = now;
                _qteDone = true;
                LogInfo($"    ✦ 斩杀 {string.Join(' ', result.Sequence)}（置信 {result.Confidence:F2}）→ 按序点击");

                foreach (var pt in result.Points)
                {
                    await TapAsync(pt, 70, ct).ConfigureAwait(false);
                    await Task.Delay(QteTapGapMs, ct).ConfigureAwait(false);
                }

                return QteState.Clicked;
            }

            private async Task<bool> CloseBaitPanelAsync(CancellationToken ct)
            {
                var img = await CaptureAsync(ct).ConfigureAwait(false);
                var usePt = FishingVision.FindUseButton(img);
                if (usePt is not null)
                {
                    await TapAsync(usePt, 60, ct).ConfigureAwait(false);
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                    if (FishingVision.ComputeCreamRatio(await CaptureAsync(ct).ConfigureAwait(false)) < _cfg.PanelCreamThreshold)
                        return true;
                }

                foreach (var blank in BlankClosePoints)
                {
                    LogInfo($"    → 点击面板外空白 ({blank}) 关闭");
                    await TapAsync(blank, 50, ct).ConfigureAwait(false);
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    if (FishingVision.ComputeCreamRatio(await CaptureAsync(ct).ConfigureAwait(false)) < _cfg.PanelCreamThreshold)
                        return true;
                }

                return false;
            }

            private async Task<bool> ChangeBaitAsync(CancellationToken ct)
            {
                LogInfo("    → 打开鱼饵面板");
                await TapAsync(_cfg.BaitIconPoint, 60, ct).ConfigureAwait(false);
                await Task.Delay(1400, ct).ConfigureAwait(false);

                var img = await CaptureAsync(ct).ConfigureAwait(false);
                if (FishingVision.ComputeCreamRatio(img) < _cfg.PanelCreamThreshold)
                {
                    LogWarn("    ! 面板未打开，重试点击鱼饵图标");
                    await TapAsync(_cfg.BaitIconPoint, 60, ct).ConfigureAwait(false);
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                    img = await CaptureAsync(ct).ConfigureAwait(false);
                    if (FishingVision.ComputeCreamRatio(img) < _cfg.PanelCreamThreshold)
                    {
                        LogError("    ✗ 鱼饵面板打不开");
                        return false;
                    }
                }

                img = await CaptureAsync(ct).ConfigureAwait(false);
                var pt = FishingVision.FindUseButton(img);
                if (pt is null)
                {
                    LogError("    ✗ 面板内找不到可用「使用」按钮，鱼饵可能已全部耗尽");
                    return false;
                }

                LogInfo($"    → 点击「使用」({pt})");
                await TapAsync(pt, 60, ct).ConfigureAwait(false);
                await Task.Delay(1600, ct).ConfigureAwait(false);

                img = await CaptureAsync(ct).ConfigureAwait(false);
                if (FishingVision.ComputeCreamRatio(img) < _cfg.PanelCreamThreshold)
                {
                    LogSuccess("    ✓ 换饵成功");
                    return true;
                }

                var pt2 = FishingVision.FindUseButton(img);
                if (pt2 is not null && (pt2.X != pt.X || pt2.Y != pt.Y))
                {
                    LogInfo($"    → 再次点击「使用」({pt2})");
                    await TapAsync(pt2, 60, ct).ConfigureAwait(false);
                    await Task.Delay(1600, ct).ConfigureAwait(false);
                    if (FishingVision.ComputeCreamRatio(await CaptureAsync(ct).ConfigureAwait(false)) < _cfg.PanelCreamThreshold)
                    {
                        LogSuccess("    ✓ 换饵成功（第二次）");
                        return true;
                    }
                }

                LogError("    ✗ 换饵失败，鱼饵面板未关闭");
                return false;
            }

            private async Task<bool> WaitSettleAsync(CancellationToken ct)
            {
                var deadline = NowSeconds() + _cfg.SettleTimeoutSeconds;
                while (NowSeconds() < deadline && !ct.IsCancellationRequested)
                {
                    var img = await CaptureAsync(ct).ConfigureAwait(false);
                    if (IsSettle(img))
                        return true;
                    if (IsIdle(img))
                    {
                        LogWarn("    ! 已回到待机界面，本轮未钓到（脱钩/超时）");
                        return false;
                    }

                    await Task.Delay(500, ct).ConfigureAwait(false);
                }

                LogWarn("    ! 等待结算超时");
                return false;
            }

            private Task<BgrImage> CaptureAsync(CancellationToken ct)
                => _device.CaptureReferenceFrameAsync(ct);

            private async Task TapAsync(FishingPoint pt, int holdMs, CancellationToken ct)
            {
                Interlocked.Increment(ref _actions);
                await _device.TapAsync(pt.X, pt.Y, holdMs, ct).ConfigureAwait(false);
            }

            private async Task HoldReelAsync(int holdMs, CancellationToken ct)
            {
                Interlocked.Increment(ref _actions);
                await _device.HoldAsync(_cfg.ReelPoint.X, _cfg.ReelPoint.Y, holdMs, ct).ConfigureAwait(false);
            }

            private async Task CastSwipeAsync(CancellationToken ct)
            {
                Interlocked.Increment(ref _actions);
                var s = _cfg.CastSwipe;
                await _device.SwipeAsync(s.X1, s.Y1, s.X2, s.Y2, s.DurationMs, ct).ConfigureAwait(false);
            }

            private async Task ReelSwipeAsync(CancellationToken ct)
            {
                Interlocked.Increment(ref _actions);
                var s = _cfg.ReelSwipe;
                await _device.SwipeAsync(s.X1, s.Y1, s.X2, s.Y2, s.DurationMs, ct).ConfigureAwait(false);
            }

            private async Task SwingAsync(bool right, CancellationToken ct)
            {
                Interlocked.Increment(ref _actions);
                var cx = _cfg.SwingCenterPoint.X;
                var cy = _cfg.SwingCenterPoint.Y;
                var dx = right ? _cfg.SwingDx : -_cfg.SwingDx;
                await _device.SwipeAsync(cx, cy, cx + dx, cy, _cfg.SwingMs, ct).ConfigureAwait(false);
            }

            private bool IsSettle(BgrImage img)
                => FishingVision.IsSettle(img.ToGrayscale(), _templates, _cfg.TemplateThreshold);

            private bool IsIdle(BgrImage img)
                => FishingVision.IsIdle(img.ToGrayscale(), _templates, _cfg.TemplateThreshold);

            private static double NowSeconds()
                => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

            private void LogInfo(string msg) => _log.Log(msg, LogLevel.Info, source: nameof(FishingBotService));
            private void LogSuccess(string msg) => _log.Log(msg, LogLevel.Success, source: nameof(FishingBotService));
            private void LogWarn(string msg) => _log.Log(msg, LogLevel.Warning, source: nameof(FishingBotService));
            private void LogError(string msg) => _log.Log(msg, LogLevel.Error, source: nameof(FishingBotService));
            private void LogDebug(string msg) => _log.Log(msg, LogLevel.Info, isDebug: true, source: nameof(FishingBotService));

            private sealed record VisionSnapshot(int? Fill, BgrImage Image, double Timestamp);

            private enum QteState
            {
                None,
                Clicked,
                Cooldown,
            }
        }

        private sealed class FishingAbortException(string message) : Exception(message);
    }
}
