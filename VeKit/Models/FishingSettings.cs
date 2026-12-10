using System;

namespace VeKit.Models
{
    public sealed class FishingPoint
    {
        public int X { get; set; }
        public int Y { get; set; }

        public FishingPoint()
        {
        }

        public FishingPoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public FishingPoint Clone() => new(X, Y);

        public override string ToString() => $"{X},{Y}";

        public static bool TryParse(string? text, out FishingPoint point)
        {
            point = new FishingPoint();
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var parts = text.Replace('，', ',').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
                return false;

            if (!double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y))
                return false;

            point = new FishingPoint((int)Math.Round(x), (int)Math.Round(y));
            return true;
        }
    }

    public sealed class FishingSwipe
    {
        public int X1 { get; set; }
        public int Y1 { get; set; }
        public int X2 { get; set; }
        public int Y2 { get; set; }
        public int DurationMs { get; set; }

        public FishingSwipe()
        {
        }

        public FishingSwipe(int x1, int y1, int x2, int y2, int durationMs)
        {
            X1 = x1;
            Y1 = y1;
            X2 = x2;
            Y2 = y2;
            DurationMs = durationMs;
        }

        public FishingSwipe Clone() => new(X1, Y1, X2, Y2, DurationMs);

        public override string ToString() => $"{X1},{Y1},{X2},{Y2},{DurationMs}";

        public static bool TryParse(string? text, out FishingSwipe swipe)
        {
            swipe = new FishingSwipe();
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var parts = text.Replace('，', ',').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 5)
                return false;

            var values = new int[5];
            for (var i = 0; i < 5; i++)
            {
                if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                    return false;
                values[i] = (int)Math.Round(parsed);
            }

            swipe = new FishingSwipe(values[0], values[1], values[2], values[3], Math.Max(10, values[4]));
            return true;
        }
    }

    public sealed class FishingSettings
    {
        public int TargetCycles { get; set; } = 10;

        // Timing
        public int CastToLiftMs { get; set; } = 6200;
        public int LiftToHoldMs { get; set; } = 800;
        public int HoldMs { get; set; } = 2000;
        public int AdjustEveryMs { get; set; } = 250;
        public int CastVerifyMs { get; set; } = 1200;
        public double SettleTimeoutSeconds { get; set; } = 30.0;

        // Frequency
        public int SwingPeriodMs { get; set; } = 300;
        public int ReelSwipeMs { get; set; } = 450;
        public double ClickPerSec { get; set; } = 3.2;
        public int ClickMs { get; set; } = 50;
        public int SwingMs { get; set; } = 80;
        public int SwingDx { get; set; } = 150;

        // Compensation
        public bool CompEnabled { get; set; } = true;
        public int HighPx { get; set; } = 1025;
        public int LowPx { get; set; } = 950;
        public double PauseSeconds { get; set; } = 0.6;
        public double PauseCooldownSeconds { get; set; } = 0.8;
        public double BoostCps { get; set; } = 4.5;
        public double BoostSeconds { get; set; } = 1.0;

        // Taps (1600x900 reference coordinate space; scaled automatically to active controller frame)
        public FishingPoint LiftPoint { get; set; } = new(1320, 722);
        public FishingPoint ReelPoint { get; set; } = new(1356, 700);
        public FishingPoint AgainPoint { get; set; } = new(1130, 754);
        public FishingPoint CastTapPoint { get; set; } = new(1350, 679);
        public FishingPoint BaitIconPoint { get; set; } = new(1103, 740);
        public FishingPoint SwingCenterPoint { get; set; } = new(297, 661);

        // Swipes (1600x900 reference coordinate space)
        public FishingSwipe CastSwipe { get; set; } = new(1344, 760, 1344, 360, 260);
        public FishingSwipe ReelSwipe { get; set; } = new(1356, 720, 1356, 650, 50);

        // Force Bar (1600x900 reference x coordinates)
        public int ThrLine { get; set; } = 970;
        public int SafeMax { get; set; } = 1085;

        // Thresholds
        public double TemplateThreshold { get; set; } = 0.72;
        public double PanelCreamThreshold { get; set; } = 0.18;

        public static FishingSettings CreateDefault() => new();

        public FishingSettings Clone() => new()
        {
            TargetCycles = TargetCycles,
            CastToLiftMs = CastToLiftMs,
            LiftToHoldMs = LiftToHoldMs,
            HoldMs = HoldMs,
            AdjustEveryMs = AdjustEveryMs,
            CastVerifyMs = CastVerifyMs,
            SettleTimeoutSeconds = SettleTimeoutSeconds,
            SwingPeriodMs = SwingPeriodMs,
            ReelSwipeMs = ReelSwipeMs,
            ClickPerSec = ClickPerSec,
            ClickMs = ClickMs,
            SwingMs = SwingMs,
            SwingDx = SwingDx,
            CompEnabled = CompEnabled,
            HighPx = HighPx,
            LowPx = LowPx,
            PauseSeconds = PauseSeconds,
            PauseCooldownSeconds = PauseCooldownSeconds,
            BoostCps = BoostCps,
            BoostSeconds = BoostSeconds,
            LiftPoint = (LiftPoint ?? new FishingPoint(1320, 722)).Clone(),
            ReelPoint = (ReelPoint ?? new FishingPoint(1356, 700)).Clone(),
            AgainPoint = (AgainPoint ?? new FishingPoint(1130, 754)).Clone(),
            CastTapPoint = (CastTapPoint ?? new FishingPoint(1350, 679)).Clone(),
            BaitIconPoint = (BaitIconPoint ?? new FishingPoint(1103, 740)).Clone(),
            SwingCenterPoint = (SwingCenterPoint ?? new FishingPoint(297, 661)).Clone(),
            CastSwipe = (CastSwipe ?? new FishingSwipe(1344, 760, 1344, 360, 260)).Clone(),
            ReelSwipe = (ReelSwipe ?? new FishingSwipe(1356, 720, 1356, 650, 50)).Clone(),
            ThrLine = ThrLine,
            SafeMax = SafeMax,
            TemplateThreshold = TemplateThreshold,
            PanelCreamThreshold = PanelCreamThreshold,
        };

        public FishingSettings Normalize()
        {
            var copy = Clone();
            copy.TargetCycles = Math.Clamp(copy.TargetCycles, 1, 999);
            copy.CastToLiftMs = Math.Clamp(copy.CastToLiftMs, 500, 30000);
            copy.LiftToHoldMs = Math.Clamp(copy.LiftToHoldMs, 0, 10000);
            copy.HoldMs = Math.Clamp(copy.HoldMs, 100, 15000);
            copy.AdjustEveryMs = Math.Clamp(copy.AdjustEveryMs, 150, 5000);
            copy.CastVerifyMs = Math.Clamp(copy.CastVerifyMs, 200, 10000);
            copy.SettleTimeoutSeconds = Math.Clamp(copy.SettleTimeoutSeconds, 5.0, 180.0);

            copy.SwingPeriodMs = Math.Clamp(copy.SwingPeriodMs, 60, 5000);
            copy.ReelSwipeMs = Math.Clamp(copy.ReelSwipeMs, 60, 5000);
            copy.ClickPerSec = Math.Clamp(copy.ClickPerSec, 0.2, 20.0);
            copy.ClickMs = Math.Clamp(copy.ClickMs, 10, 500);
            copy.SwingMs = Math.Clamp(copy.SwingMs, 20, 1000);
            copy.SwingDx = Math.Clamp(copy.SwingDx, 20, 600);

            copy.HighPx = Math.Clamp(copy.HighPx, 458, 1102);
            copy.LowPx = Math.Clamp(copy.LowPx, 458, 1102);
            copy.PauseSeconds = Math.Clamp(copy.PauseSeconds, 0.05, 10.0);
            copy.PauseCooldownSeconds = Math.Clamp(copy.PauseCooldownSeconds, 0.1, 30.0);
            copy.BoostCps = Math.Clamp(copy.BoostCps, 0.0, 20.0);
            copy.BoostSeconds = Math.Clamp(copy.BoostSeconds, 0.1, 15.0);

            copy.ThrLine = Math.Clamp(copy.ThrLine, 458, 1102);
            copy.SafeMax = Math.Clamp(copy.SafeMax, 458, 1102);
            copy.TemplateThreshold = Math.Clamp(copy.TemplateThreshold, 0.1, 0.99);
            copy.PanelCreamThreshold = Math.Clamp(copy.PanelCreamThreshold, 0.01, 0.95);
            return copy;
        }
    }
}
