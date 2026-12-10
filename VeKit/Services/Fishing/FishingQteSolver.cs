using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VeKit.Models;

namespace VeKit.Services.Fishing
{
    public sealed record QteSolveResult(
        IReadOnlyList<FishingPoint> Points,
        IReadOnlyList<string> Sequence,
        double Confidence,
        bool BarSeen);

    /// <summary>
    /// Faithful C# port of sgs-fishing-bot/tools/qte.py:
    /// Dual-path (Hough circle equal-spacing chains + row grid scan) + 14-view adaptive glyph matching + 3-frame voting.
    /// </summary>
    public sealed class FishingQteSolver
    {
        public const int BarY = 173;
        public const int Half = 32;
        public const int BandY0 = 60;
        public const int BandY1 = 280;
        public const int BandX0 = 150;
        public const int BandX1 = 1500;
        public const int RMin = 34;
        public const int RMax = 64;
        public const int HoughMinDist = 70;
        public const int HoughParam2 = 25;
        public const int SpacingMin = 75;
        public const int SpacingMax = 150;
        public const int RowYTol = 16;
        public const int GridMinN = 4;
        public const int GridMaxN = 8;
        public const int GridCenter = 800;

        public const double MinConf = 0.05;
        public const int HistFrames = 3;
        public const int NmsXy = 12;
        public const double RefineMargin = 0.12;

        public static readonly string[] Keys = ["左", "右", "上", "下", "风", "火", "电", "雷"];

        public static readonly IReadOnlyDictionary<string, FishingPoint> PadPoints = new Dictionary<string, FishingPoint>
        {
            ["上"] = new(297, 545),
            ["下"] = new(297, 775),
            ["左"] = new(183, 661),
            ["右"] = new(410, 661),
            ["风"] = new(1304, 547),
            ["火"] = new(1190, 661),
            ["电"] = new(1417, 662),
            ["雷"] = new(1305, 773),
        };

        private static readonly (int Dx, int Dy)[] AlignOffsets =
        [
            (0, 0), (-3, 0), (3, 0), (0, -3), (0, 3),
            (-3, -3), (3, 3), (-3, 3), (3, -3),
        ];

        private static readonly int[] GridSpacings = [90, 100, 110, 120, 130];

        private readonly float[][] _tplZeroMean;
        private readonly double[] _tplEnergy;
        private readonly List<(string Signature, float[][] Vecs)> _history = new();
        private bool _barSeen;
        private (int Spacing, int Count)? _gridGeom;

        public FishingQteSolver(float[][] glyphTemplates)
        {
            if (glyphTemplates is null || glyphTemplates.Length != 8)
                throw new ArgumentException("字形模板必须包含 8 个 32x32 模板。", nameof(glyphTemplates));

            _tplZeroMean = new float[8][];
            _tplEnergy = new double[8];
            for (var i = 0; i < 8; i++)
            {
                var tpl = glyphTemplates[i];
                if (tpl is null || tpl.Length != 1024)
                    throw new ArgumentException($"第 {i} 个字形模板尺寸必须为 32x32。", nameof(glyphTemplates));

                var mean = 0.0;
                for (var k = 0; k < 1024; k++) mean += tpl[k];
                mean /= 1024.0;

                var zm = new float[1024];
                var energy = 0.0;
                for (var k = 0; k < 1024; k++)
                {
                    var d = (float)(tpl[k] - mean);
                    zm[k] = d;
                    energy += d * d;
                }

                _tplZeroMean[i] = zm;
                _tplEnergy[i] = energy;
            }
        }

        public static FishingQteSolver LoadFromDirectory(string fishingAssetsDirectory)
        {
            var npyPath = Path.Combine(fishingAssetsDirectory, "glyph", "all.npy");
            var (data, shape) = ImageMath.LoadNpyUInt8(npyPath);
            if (shape.Length != 3 || shape[0] != 8 || shape[1] != 32 || shape[2] != 32)
                throw new InvalidDataException($"字形模板形状异常：期望 (8,32,32)，实际 ({string.Join(",", shape)})");

            var templates = new float[8][];
            for (var i = 0; i < 8; i++)
            {
                var arr = new float[1024];
                var off = i * 1024;
                for (var k = 0; k < 1024; k++)
                    arr[k] = data[off + k] / 255f;
                templates[i] = arr;
            }

            return new FishingQteSolver(templates);
        }

        public void Reset()
        {
            _history.Clear();
            _barSeen = false;
            _gridGeom = null;
        }

        public QteSolveResult Solve(BgrImage frame)
        {
            if (frame is null) throw new ArgumentNullException(nameof(frame));

            var (seq, conf) = ReadSequence(frame);
            var pts = new FishingPoint[seq.Count];
            for (var i = 0; i < seq.Count; i++)
                pts[i] = PadPoints[seq[i]];

            return new QteSolveResult(pts, seq, conf, _barSeen);
        }

        public (string? Key, double Score, double Margin, float[]? Vec) ClassifyFull(BgrImage frame, int cx, int cy = BarY)
        {
            var vec = ScoreVec(frame, cx, cy);
            if (vec is null)
                return (null, 0.0, 0.0, null);
            var (k, s, m) = FromVec(vec);
            return (k, s, m, vec);
        }

        private (List<string> Sequence, double Confidence) ReadSequence(BgrImage frame)
        {
            var candidates = new List<(List<(int X, int Y, int R)> Centers, float[][] Vecs)>();
            var allCircles = DetectAllCircles(frame);

            // Path 1: Hough circles -> row clusters -> equal-spacing chains
            var houghCenters = SelectBestHoughChain(frame, allCircles);
            if (houghCenters is not null)
            {
                var vecs = ScoreCenters(frame, houghCenters);
                if (vecs is not null)
                    candidates.Add((houghCenters, vecs));
            }

            // Path 2: Direct row grid scan (center 800 + spacing 90..130 + 4..8 chars)
            var gridGot = ScanGrid(frame, allCircles);
            if (gridGot is not null)
                candidates.Add(gridGot.Value);

            if (candidates.Count == 0)
            {
                _history.Clear();
                _barSeen = false;
                return (new List<string>(), 0.0);
            }

            var best = candidates[0];
            var bestQuality = EvaluateCandidateQuality(best);
            for (var i = 1; i < candidates.Count; i++)
            {
                var q = EvaluateCandidateQuality(candidates[i]);
                if (q > bestQuality)
                {
                    bestQuality = q;
                    best = candidates[i];
                }
            }

            var (seq, conf) = Vote(BuildSignature(best.Centers), best.Vecs);
            _barSeen = conf >= MinConf;
            return (seq, conf);
        }

        private static double EvaluateCandidateQuality((List<(int X, int Y, int R)> Centers, float[][] Vecs) item)
        {
            var minMargin = double.MaxValue;
            for (var i = 0; i < item.Vecs.Length; i++)
            {
                var (_, _, m) = FromVec(item.Vecs[i]);
                if (m < minMargin) minMargin = m;
            }
            return minMargin + 0.001 * item.Centers.Count;
        }

        private float[][]? ScoreCenters(BgrImage frame, List<(int X, int Y, int R)> centers)
        {
            var vecs = new float[centers.Count][];
            for (var i = 0; i < centers.Count; i++)
            {
                var v = ScoreVec(frame, centers[i].X, centers[i].Y);
                if (v is null) return null;
                vecs[i] = v;
            }
            return vecs;
        }

        private List<float[]> ExtractGlyphs(BgrImage frame, int cx, int cy)
        {
            var x0 = cx - Half;
            var y0 = cy - Half;
            var x1 = cx + Half;
            var y1 = cy + Half;
            if (x0 < 0 || y0 < 0 || x1 > frame.Width || y1 > frame.Height)
                return new List<float[]>();

            const int pw = Half * 2;
            const int ph = Half * 2;
            var vRaw = new byte[pw * ph];
            var src = frame.Data;
            var stride = frame.Width * 3;

            for (var y = 0; y < ph; y++)
            {
                var sRow = (y0 + y) * stride + x0 * 3;
                var dRow = y * pw;
                for (var x = 0; x < pw; x++)
                {
                    var off = sRow + x * 3;
                    var b = src[off];
                    var g = src[off + 1];
                    var r = src[off + 2];
                    vRaw[dRow + x] = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                }
            }

            var v = GaussianBlur3x3(vRaw, pw, ph);

            // Build 14 binary masks (2 Otsu + 6 percentile + 6 fixed)
            var masks = new List<byte[]>(14);
            var otsuThr = ComputeOtsuThreshold(v);
            masks.Add(ThresholdBinary(v, otsuThr, invert: false));
            masks.Add(ThresholdBinary(v, otsuThr, invert: true));

            var (p25, p50, p75) = ComputePercentiles(v);
            double[] relThresholds = [(p25 + p75) * 0.5, p50, p75];
            foreach (var thr in relThresholds)
            {
                masks.Add(ThresholdBinary(v, thr, invert: false));
                masks.Add(ThresholdBinary(v, thr, invert: true));
            }

            double[] fixedThresholds = [90.0, 120.0, 150.0];
            foreach (var thr in fixedThresholds)
            {
                masks.Add(ThresholdBinary(v, thr, invert: false));
                masks.Add(ThresholdBinary(v, thr, invert: true));
            }

            var glyphs = new List<float[]>(masks.Count);
            const double totalPixels = pw * ph;
            foreach (var mask in masks)
            {
                var fg = 0;
                var minX = pw;
                var maxX = -1;
                var minY = ph;
                var maxY = -1;

                for (var y = 0; y < ph; y++)
                {
                    var row = y * pw;
                    for (var x = 0; x < pw; x++)
                    {
                        if (mask[row + x] != 0)
                        {
                            fg++;
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }

                var frac = fg / totalPixels;
                if (frac > 0.80 || frac < 0.04 || fg < 50)
                    continue;

                var bw = maxX - minX + 1;
                var bh = maxY - minY + 1;
                if (bw < 8 || bh < 8)
                    continue;

                var cropped = new byte[bw * bh];
                for (var y = 0; y < bh; y++)
                {
                    Buffer.BlockCopy(mask, (minY + y) * pw + minX, cropped, y * bw, bw);
                }

                glyphs.Add(ImageMath.ResizeAreaNormalized(cropped, bw, bh, 32, 32));
            }

            return glyphs;
        }

        private float[]? SingleVec(BgrImage frame, int cx, int cy)
        {
            var glyphs = ExtractGlyphs(frame, cx, cy);
            if (glyphs.Count == 0)
                return null;

            var scores = new float[8];
            Array.Fill(scores, -1f);

            foreach (var g in glyphs)
            {
                for (var i = 0; i < 8; i++)
                {
                    var r = ImageMath.ComputeSameSizeNcc(g, _tplZeroMean[i], _tplEnergy[i]);
                    if (r > scores[i])
                        scores[i] = r;
                }
            }

            return scores;
        }

        private float[]? ScoreVec(BgrImage frame, int cx, int cy)
        {
            var vec = SingleVec(frame, cx, cy);
            if (vec is null)
                return null;

            var (_, _, margin) = FromVec(vec);
            if (margin >= RefineMargin)
                return vec;

            for (var o = 1; o < AlignOffsets.Length; o++)
            {
                var (dx, dy) = AlignOffsets[o];
                var v = SingleVec(frame, cx + dx, cy + dy);
                if (v is null) continue;
                for (var i = 0; i < 8; i++)
                {
                    if (v[i] > vec[i])
                        vec[i] = v[i];
                }
            }

            return vec;
        }

        private static (string Key, double TopScore, double Margin) FromVec(float[] vec)
        {
            var bestIdx = 0;
            var best1 = float.NegativeInfinity;
            var best2 = float.NegativeInfinity;
            for (var i = 0; i < vec.Length; i++)
            {
                var val = vec[i];
                if (val > best1)
                {
                    best2 = best1;
                    best1 = val;
                    bestIdx = i;
                }
                else if (val > best2)
                {
                    best2 = val;
                }
            }

            return (Keys[bestIdx], best1, best1 - best2);
        }

        private List<(int X, int Y, int R)>? SelectBestHoughChain(BgrImage frame, List<(int X, int Y, int R)> circles)
        {
            if (circles.Count == 0)
                return null;

            var cache = new Dictionary<(int X, int Y), float[]?>();
            List<(int X, int Y, int R)>? bestGrid = null;
            var bestScore = double.NegativeInfinity;

            foreach (var (row, cy) in ClusterCandidateRows(circles))
            {
                foreach (var xs in FitChains(row))
                {
                    var chain = new List<(int X, int Y, int R)>(xs.Count);
                    for (var i = 0; i < xs.Count; i++)
                        chain.Add((xs[i], cy, 50));

                    var (meanS, medM) = EvaluateChainQuality(frame, chain, cache);
                    if (medM < 0.06)
                        continue;

                    var score = meanS + 0.002 * chain.Count;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestGrid = chain;
                    }
                }
            }

            return bestGrid;
        }

        private (double MeanScore, double MedianMargin) EvaluateChainQuality(
            BgrImage frame,
            List<(int X, int Y, int R)> chain,
            Dictionary<(int X, int Y), float[]?> cache)
        {
            var scores = new double[chain.Count];
            var margins = new double[chain.Count];
            var sumScores = 0.0;

            for (var i = 0; i < chain.Count; i++)
            {
                var key = (chain[i].X, chain[i].Y);
                if (!cache.TryGetValue(key, out var vec))
                {
                    vec = SingleVec(frame, key.X, key.Y);
                    cache[key] = vec;
                }

                if (vec is null)
                    return (-1.0, -1.0);

                var (_, s, m) = FromVec(vec);
                scores[i] = s;
                margins[i] = m;
                sumScores += s;
            }

            Array.Sort(margins);
            var mid = margins.Length / 2;
            var medMargin = (margins.Length & 1) == 0
                ? (margins[mid - 1] + margins[mid]) * 0.5
                : margins[mid];

            return (sumScores / chain.Count, medMargin);
        }

        private static List<(List<(int X, int Y, int R)> Row, int Cy)> ClusterCandidateRows(List<(int X, int Y, int R)> circles)
        {
            var seen = new HashSet<string>();
            var rows = new List<(List<(int X, int Y, int R)>, int)>();

            foreach (var c in circles)
            {
                var row = circles.Where(d => Math.Abs(d.Y - c.Y) <= RowYTol).OrderBy(z => z.X).ToList();
                if (row.Count < GridMinN)
                    continue;

                var key = string.Join(",", row.Select(d => d.X));
                if (!seen.Add(key))
                    continue;

                var ys = row.Select(d => d.Y).OrderBy(y => y).ToArray();
                var medY = (ys.Length & 1) == 0
                    ? (int)Math.Round((ys[ys.Length / 2 - 1] + ys[ys.Length / 2]) * 0.5)
                    : ys[ys.Length / 2];

                rows.Add((row, medY));
            }

            return rows;
        }

        private static List<List<int>> FitChains(List<(int X, int Y, int R)> circles)
        {
            var xs = circles.Select(c => c.X).ToList();
            var diffs = new List<int>();
            for (var i = 0; i < xs.Count - 1; i++)
            {
                var diff = xs[i + 1] - xs[i];
                if (diff >= SpacingMin && diff <= SpacingMax)
                    diffs.Add(diff);
            }

            double d = 120.0;
            if (diffs.Count > 0)
            {
                diffs.Sort();
                var mid = diffs.Count / 2;
                d = (diffs.Count & 1) == 0 ? (diffs[mid - 1] + diffs[mid]) * 0.5 : diffs[mid];
            }

            var tol = Math.Max(14, (int)(d * 0.16));
            var filled = new List<int>(xs.Count + 4);
            for (var i = 0; i < xs.Count; i++)
            {
                if (i > 0)
                {
                    var gap = xs[i] - xs[i - 1];
                    if (gap >= 1.7 * d && gap <= 2.3 * d)
                        filled.Add((int)Math.Round((xs[i] + xs[i - 1]) * 0.5));
                }
                filled.Add(xs[i]);
            }

            var seen = new HashSet<string>();
            var chains = new List<List<int>>();

            foreach (var start in filled)
            {
                var chain = new List<int> { start };
                var cur = start;
                while (chain.Count < GridMaxN)
                {
                    var bestNext = -1;
                    var bestErr = double.MaxValue;
                    for (var k = 0; k < filled.Count; k++)
                    {
                        var x = filled[k];
                        var step = x - cur;
                        if (x > cur && step >= d - tol && step <= d + tol)
                        {
                            var err = Math.Abs(x - (cur + d));
                            if (err < bestErr)
                            {
                                bestErr = err;
                                bestNext = x;
                            }
                        }
                    }

                    if (bestNext < 0)
                        break;

                    cur = bestNext;
                    chain.Add(cur);
                }

                for (var i = 0; i < chain.Count; i++)
                {
                    for (var j = i + GridMinN; j <= chain.Count; j++)
                    {
                        var sub = chain.GetRange(i, j - i);
                        var sig = string.Join(",", sub);
                        if (seen.Add(sig))
                            chains.Add(sub);
                    }
                }
            }

            return chains;
        }

        private (List<(int X, int Y, int R)> Centers, float[][] Vecs)? ScanGrid(BgrImage frame, List<(int X, int Y, int R)> allCircles)
        {
            if (_gridGeom is { } cached)
            {
                var cachedXs = BuildGridXs(cached.Spacing, cached.Count);
                if (VerifyGridGeom(frame, cachedXs) is not null)
                {
                    var cachedCenters = cachedXs.Select(x => (x, BarY, 50)).ToList();
                    var cachedVecs = ScoreCenters(frame, cachedCenters);
                    if (cachedVecs is not null)
                        return (cachedCenters, cachedVecs);
                }
                _gridGeom = null;
            }

            var energy = BuildRowEnergy(frame);
            var ranked = new List<(int Hits, double Energy, int Spacing, int Count, int[] Xs)>(25);

            foreach (var d in GridSpacings)
            {
                for (var n = GridMinN; n <= GridMaxN; n++)
                {
                    var xs = BuildGridXs(d, n);
                    var hits = 0;
                    var eSum = 0.0;
                    for (var i = 0; i < xs.Length; i++)
                    {
                        var x = xs[i];
                        for (var c = 0; c < allCircles.Count; c++)
                        {
                            if (Math.Abs(x - allCircles[c].X) <= 18)
                            {
                                hits++;
                                break;
                            }
                        }
                        eSum += energy(x);
                    }
                    ranked.Add((hits, eSum / xs.Length, d, n, xs));
                }
            }

            ranked.Sort((a, b) =>
            {
                var cmp = b.Hits.CompareTo(a.Hits);
                return cmp != 0 ? cmp : b.Energy.CompareTo(a.Energy);
            });

            (double Quality, int Spacing, int Count, int[] Xs)? best = null;
            var checkLimit = Math.Min(3, ranked.Count);
            for (var i = 0; i < checkLimit; i++)
            {
                var (_, _, d, n, xs) = ranked[i];
                var q = VerifyGridGeom(frame, xs);
                if (q is null) continue;
                if (best is null || q.Value > best.Value.Quality)
                    best = (q.Value, d, n, xs);
            }

            if (best is null)
                return null;

            _gridGeom = (best.Value.Spacing, best.Value.Count);
            var centers = best.Value.Xs.Select(x => (x, BarY, 50)).ToList();
            var vecs = ScoreCenters(frame, centers);
            return vecs is null ? null : (centers, vecs);
        }

        private double? VerifyGridGeom(BgrImage frame, int[] xs)
        {
            var scores = new double[xs.Length];
            var margins = new double[xs.Length];
            var minS = double.MaxValue;
            var sumS = 0.0;

            for (var i = 0; i < xs.Length; i++)
            {
                var v = SingleVec(frame, xs[i], BarY);
                if (v is null) return null;
                var (_, s, m) = FromVec(v);
                scores[i] = s;
                margins[i] = m;
                sumS += s;
                if (s < minS) minS = s;
            }

            Array.Sort(margins);
            var mid = margins.Length / 2;
            var medM = (margins.Length & 1) == 0 ? (margins[mid - 1] + margins[mid]) * 0.5 : margins[mid];
            if (medM < 0.06 || minS < 0.30)
                return null;

            return xs.Length + 0.1 * (sumS / xs.Length);
        }

        private static int[] BuildGridXs(int d, int n)
        {
            var xs = new int[n];
            var half = (n - 1) * 0.5;
            for (var i = 0; i < n; i++)
                xs[i] = (int)Math.Round(GridCenter + (i - half) * d);
            return xs;
        }

        private static Func<int, double> BuildRowEnergy(BgrImage frame)
        {
            var y0 = Math.Clamp(BarY - 30, 0, frame.Height - 1);
            var y1 = Math.Clamp(BarY + 30, y0 + 1, frame.Height);
            var w = frame.Width;
            var total = Math.Max(0, w - 1);
            var gx = new double[total];
            var src = frame.Data;
            var stride = w * 3;

            for (var y = y0; y < y1; y++)
            {
                var rowOff = y * stride;
                var prev = (src[rowOff] * 114 + src[rowOff + 1] * 587 + src[rowOff + 2] * 299) * 0.001;
                for (var x = 0; x < total; x++)
                {
                    var off = rowOff + (x + 1) * 3;
                    var cur = (src[off] * 114 + src[off + 1] * 587 + src[off + 2] * 299) * 0.001;
                    gx[x] += Math.Abs(cur - prev);
                    prev = cur;
                }
            }

            var integ = new double[total + 1];
            for (var x = 0; x < total; x++)
                integ[x + 1] = integ[x] + gx[x];

            return x =>
            {
                var a = Math.Clamp(x - 40, 0, total);
                var b = Math.Clamp(x + 40, 0, total);
                return b > a ? (integ[b] - integ[a]) / (b - a) : 0.0;
            };
        }

        private static string BuildSignature(List<(int X, int Y, int R)> centers)
        {
            var buckets = new int[centers.Count];
            for (var i = 0; i < centers.Count; i++)
                buckets[i] = (int)Math.Round(centers[i].X / 8.0);
            return $"{centers.Count}:{string.Join(",", buckets)}";
        }

        private (List<string> Sequence, double Confidence) Vote(string sig, float[][] vecs)
        {
            if (_history.Count > 0 && !string.Equals(_history[^1].Signature, sig, StringComparison.Ordinal))
                _history.Clear();

            _history.Add((sig, vecs));
            if (_history.Count > HistFrames)
                _history.RemoveAt(0);

            var n = vecs.Length;
            var acc = new float[n][];
            for (var i = 0; i < n; i++)
                acc[i] = new float[8];

            var used = 0;
            foreach (var (_, vs) in _history)
            {
                if (vs.Length != n) continue;
                for (var i = 0; i < n; i++)
                {
                    for (var k = 0; k < 8; k++)
                        acc[i][k] += vs[i][k];
                }
                used++;
            }

            if (used == 0)
                return (new List<string>(), 0.0);

            var seq = new List<string>(n);
            var minMargin = double.MaxValue;
            for (var i = 0; i < n; i++)
            {
                for (var k = 0; k < 8; k++)
                    acc[i][k] /= used;

                var (key, _, margin) = FromVec(acc[i]);
                seq.Add(key);
                if (margin < minMargin)
                    minMargin = margin;
            }

            return (seq, minMargin);
        }

        /// <summary>
        /// Pure C# HOUGH_GRADIENT circle detector matching OpenCV parameters:
        /// dp=1.2, minDist=70, param1=90, param2=25, minRadius=34, maxRadius=64.
        /// </summary>
        private static List<(int X, int Y, int R)> DetectAllCircles(BgrImage frame)
        {
            var x0 = Math.Clamp(BandX0, 0, frame.Width);
            var x1 = Math.Clamp(BandX1, x0, frame.Width);
            var y0 = Math.Clamp(BandY0, 0, frame.Height);
            var y1 = Math.Clamp(BandY1, y0, frame.Height);
            var bw = x1 - x0;
            var bh = y1 - y0;
            if (bw < RMax * 2 || bh < RMax * 2)
                return new List<(int X, int Y, int R)>();

            // Extract grayscale band
            var gray = new byte[bw * bh];
            var src = frame.Data;
            var stride = frame.Width * 3;
            for (var y = 0; y < bh; y++)
            {
                var sRow = (y0 + y) * stride + x0 * 3;
                var dRow = y * bw;
                for (var x = 0; x < bw; x++)
                {
                    var off = sRow + x * 3;
                    gray[dRow + x] = (byte)((src[off] * 114 + src[off + 1] * 587 + src[off + 2] * 299 + 500) / 1000);
                }
            }

            var blurred = GaussianBlur5x5Sigma12(gray, bw, bh);

            // Sobel 3x3 gradients
            var gx = new float[bw * bh];
            var gy = new float[bw * bh];
            var mag = new float[bw * bh];

            for (var y = 1; y < bh - 1; y++)
            {
                var rPrev = (y - 1) * bw;
                var rCur = y * bw;
                var rNext = (y + 1) * bw;
                for (var x = 1; x < bw - 1; x++)
                {
                    var dx = -blurred[rPrev + x - 1] + blurred[rPrev + x + 1]
                           - 2f * blurred[rCur + x - 1] + 2f * blurred[rCur + x + 1]
                           - blurred[rNext + x - 1] + blurred[rNext + x + 1];
                    var dy = -blurred[rPrev + x - 1] - 2f * blurred[rPrev + x] - blurred[rPrev + x + 1]
                           + blurred[rNext + x - 1] + 2f * blurred[rNext + x] + blurred[rNext + x + 1];
                    var idx = rCur + x;
                    gx[idx] = dx;
                    gy[idx] = dy;
                    mag[idx] = MathF.Sqrt(dx * dx + dy * dy);
                }
            }

            // Canny edges (high=90, low=45)
            const float highThr = 90f;
            const float lowThr = 45f;
            var edges = ComputeCannyEdges(gx, gy, mag, bw, bh, lowThr, highThr);

            // Hough gradient center accumulator (dp = 1.2)
            const float dp = 1.2f;
            const float idp = 1f / dp;
            var accW = (int)Math.Ceiling(bw * idp) + 2;
            var accH = (int)Math.Ceiling(bh * idp) + 2;
            var acc = new int[accW * accH];
            var edgePoints = new List<(int X, int Y)>(8192);

            for (var y = 1; y < bh - 1; y++)
            {
                var row = y * bw;
                for (var x = 1; x < bw - 1; x++)
                {
                    var idx = row + x;
                    if (edges[idx] == 0) continue;

                    var m = mag[idx];
                    if (m < 1e-3f) continue;

                    edgePoints.Add((x, y));
                    var ux = gx[idx] / m;
                    var uy = gy[idx] / m;

                    for (var dir = -1; dir <= 1; dir += 2)
                    {
                        var stepX = ux * dir;
                        var stepY = uy * dir;
                        for (var r = RMin; r <= RMax; r++)
                        {
                            var cx = (int)MathF.Round((x + stepX * r) * idp) + 1;
                            var cy = (int)MathF.Round((y + stepY * r) * idp) + 1;
                            if (cx >= 1 && cx < accW - 1 && cy >= 1 && cy < accH - 1)
                                acc[cy * accW + cx]++;
                        }
                    }
                }
            }

            if (edgePoints.Count == 0)
                return new List<(int X, int Y, int R)>();

            // Find local maxima in accumulator >= threshold
            var centerThreshold = Math.Max(12, HoughParam2 / 2);
            var centers = new List<(int Votes, float Cx, float Cy)>();
            for (var y = 1; y < accH - 1; y++)
            {
                var row = y * accW;
                for (var x = 1; x < accW - 1; x++)
                {
                    var v = acc[row + x];
                    if (v < centerThreshold) continue;
                    if (v > acc[row + x - 1] && v >= acc[row + x + 1]
                        && v > acc[row - accW + x] && v >= acc[row + accW + x])
                    {
                        centers.Add((v, (x - 1) * dp, (y - 1) * dp));
                    }
                }
            }

            centers.Sort((a, b) => b.Votes.CompareTo(a.Votes));

            // Verify radius via edge distance histogram + enforce minDist
            var rawCircles = new List<(int X, int Y, int R)>();
            var minDist2 = HoughMinDist * HoughMinDist;
            var rMin2 = (RMin - 2) * (RMin - 2);
            var rMax2 = (RMax + 2) * (RMax + 2);
            var rHist = new int[RMax - RMin + 1];
            var maxCentersToCheck = Math.Min(centers.Count, 200);

            for (var c = 0; c < maxCentersToCheck; c++)
            {
                var (_, cx, cy) = centers[c];

                var tooClose = false;
                for (var k = 0; k < rawCircles.Count; k++)
                {
                    var ddx = cx - (rawCircles[k].X - x0);
                    var ddy = cy - (rawCircles[k].Y - y0);
                    if (ddx * ddx + ddy * ddy < minDist2)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (tooClose) continue;

                Array.Clear(rHist);
                for (var e = 0; e < edgePoints.Count; e++)
                {
                    var ddx = edgePoints[e].X - cx;
                    var ddy = edgePoints[e].Y - cy;
                    var d2 = ddx * ddx + ddy * ddy;
                    if (d2 < rMin2 || d2 > rMax2) continue;
                    var r = (int)MathF.Round(MathF.Sqrt(d2));
                    if (r >= RMin && r <= RMax)
                        rHist[r - RMin]++;
                }

                // 3-bin smoothed peak (tolerance +-1px on radius)
                var bestVotes = 0;
                var bestR = RMin;
                for (var r = 0; r < rHist.Length; r++)
                {
                    var sum = rHist[r];
                    if (r > 0) sum += rHist[r - 1];
                    if (r + 1 < rHist.Length) sum += rHist[r + 1];
                    if (sum > bestVotes)
                    {
                        bestVotes = sum;
                        bestR = RMin + r;
                    }
                }

                if (bestVotes >= HoughParam2)
                {
                    rawCircles.Add(((int)MathF.Round(cx) + x0, (int)MathF.Round(cy) + y0, bestR));
                }
            }

            if (rawCircles.Count == 0)
                return rawCircles;

            rawCircles.Sort((a, b) => a.X.CompareTo(b.X));

            // Concentric NMS merge matching qte.py
            var mergedGroups = new List<List<(int X, int Y, int R)>>();
            foreach (var c in rawCircles)
            {
                if (mergedGroups.Count > 0
                    && Math.Abs(c.X - mergedGroups[^1][0].X) <= NmsXy
                    && Math.Abs(c.Y - mergedGroups[^1][0].Y) <= NmsXy)
                {
                    mergedGroups[^1].Add(c);
                }
                else
                {
                    mergedGroups.Add([c]);
                }
            }

            var result = new List<(int X, int Y, int R)>(mergedGroups.Count);
            foreach (var grp in mergedGroups)
            {
                var mx = MedianInt(grp.Select(g => g.X).ToArray());
                var my = MedianInt(grp.Select(g => g.Y).ToArray());
                var mr = MedianInt(grp.Select(g => g.R).ToArray());
                result.Add((mx, my, mr));
            }

            return result;
        }

        private static byte[] ComputeCannyEdges(float[] gx, float[] gy, float[] mag, int w, int h, float lowThr, float highThr)
        {
            var nms = new byte[w * h]; // 0 = none, 1 = weak, 2 = strong
            var strongQueue = new Queue<int>(4096);

            for (var y = 1; y < h - 1; y++)
            {
                var row = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = row + x;
                    var m = mag[idx];
                    if (m < lowThr) continue;

                    var ax = MathF.Abs(gx[idx]);
                    var ay = MathF.Abs(gy[idx]);
                    float m1, m2;

                    if (ay <= ax * 0.41421356f)
                    {
                        m1 = mag[idx - 1];
                        m2 = mag[idx + 1];
                    }
                    else if (ax <= ay * 0.41421356f)
                    {
                        m1 = mag[idx - w];
                        m2 = mag[idx + w];
                    }
                    else if (gx[idx] * gy[idx] > 0)
                    {
                        m1 = mag[idx - w - 1];
                        m2 = mag[idx + w + 1];
                    }
                    else
                    {
                        m1 = mag[idx - w + 1];
                        m2 = mag[idx + w - 1];
                    }

                    if (m >= m1 && m >= m2)
                    {
                        if (m >= highThr)
                        {
                            nms[idx] = 2;
                            strongQueue.Enqueue(idx);
                        }
                        else
                        {
                            nms[idx] = 1;
                        }
                    }
                }
            }

            // Hysteresis tracking
            while (strongQueue.Count > 0)
            {
                var idx = strongQueue.Dequeue();
                var y = idx / w;
                var x = idx - y * w;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = y + dy;
                    if (ny <= 0 || ny >= h - 1) continue;
                    var nRow = ny * w;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        if (nx <= 0 || nx >= w - 1) continue;
                        var nIdx = nRow + nx;
                        if (nms[nIdx] == 1)
                        {
                            nms[nIdx] = 2;
                            strongQueue.Enqueue(nIdx);
                        }
                    }
                }
            }

            var edges = new byte[w * h];
            for (var i = 0; i < edges.Length; i++)
                edges[i] = nms[i] == 2 ? (byte)255 : (byte)0;
            return edges;
        }

        private static byte[] GaussianBlur3x3(byte[] src, int w, int h)
        {
            var dst = new byte[w * h];
            for (var y = 0; y < h; y++)
            {
                var ym1 = Math.Max(0, y - 1) * w;
                var y0 = y * w;
                var yp1 = Math.Min(h - 1, y + 1) * w;
                for (var x = 0; x < w; x++)
                {
                    var xm1 = Math.Max(0, x - 1);
                    var xp1 = Math.Min(w - 1, x + 1);
                    var sum = src[ym1 + xm1] + 2 * src[ym1 + x] + src[ym1 + xp1]
                            + 2 * src[y0 + xm1] + 4 * src[y0 + x] + 2 * src[y0 + xp1]
                            + src[yp1 + xm1] + 2 * src[yp1 + x] + src[yp1 + xp1];
                    dst[y0 + x] = (byte)((sum + 8) >> 4);
                }
            }
            return dst;
        }

        private static byte[] GaussianBlur5x5Sigma12(byte[] src, int w, int h)
        {
            // Separable 1D kernel for sigma = 1.2: [0.0924, 0.2414, 0.3324, 0.2414, 0.0924]
            const float k0 = 0.33240f;
            const float k1 = 0.24140f;
            const float k2 = 0.09240f;

            var tmp = new float[w * h];
            for (var y = 0; y < h; y++)
            {
                var row = y * w;
                for (var x = 0; x < w; x++)
                {
                    var xm2 = Math.Max(0, x - 2);
                    var xm1 = Math.Max(0, x - 1);
                    var xp1 = Math.Min(w - 1, x + 1);
                    var xp2 = Math.Min(w - 1, x + 2);
                    tmp[row + x] = k2 * (src[row + xm2] + src[row + xp2])
                                 + k1 * (src[row + xm1] + src[row + xp1])
                                 + k0 * src[row + x];
                }
            }

            var dst = new byte[w * h];
            for (var y = 0; y < h; y++)
            {
                var ym2 = Math.Max(0, y - 2) * w;
                var ym1 = Math.Max(0, y - 1) * w;
                var y0 = y * w;
                var yp1 = Math.Min(h - 1, y + 1) * w;
                var yp2 = Math.Min(h - 1, y + 2) * w;
                for (var x = 0; x < w; x++)
                {
                    var v = k2 * (tmp[ym2 + x] + tmp[yp2 + x])
                          + k1 * (tmp[ym1 + x] + tmp[yp1 + x])
                          + k0 * tmp[y0 + x];
                    dst[y0 + x] = (byte)Math.Clamp((int)(v + 0.5f), 0, 255);
                }
            }

            return dst;
        }

        private static double ComputeOtsuThreshold(byte[] data)
        {
            var hist = new int[256];
            for (var i = 0; i < data.Length; i++)
                hist[data[i]]++;

            double total = data.Length;
            double sum = 0.0;
            for (var t = 0; t < 256; t++)
                sum += t * hist[t];

            double sumB = 0.0;
            double wB = 0.0;
            double maxVar = -1.0;
            var bestT = 0;

            for (var t = 0; t < 256; t++)
            {
                wB += hist[t];
                if (wB <= 0) continue;
                var wF = total - wB;
                if (wF <= 0) break;

                sumB += t * hist[t];
                var mB = sumB / wB;
                var mF = (sum - sumB) / wF;
                var diff = mB - mF;
                var between = wB * wF * diff * diff;
                if (between > maxVar)
                {
                    maxVar = between;
                    bestT = t;
                }
            }

            return bestT;
        }

        private static (double P25, double P50, double P75) ComputePercentiles(byte[] data)
        {
            var copy = (byte[])data.Clone();
            Array.Sort(copy);
            return (PercentileSorted(copy, 0.25), PercentileSorted(copy, 0.50), PercentileSorted(copy, 0.75));
        }

        private static double PercentileSorted(byte[] sorted, double p)
        {
            var pos = p * (sorted.Length - 1);
            var lo = (int)Math.Floor(pos);
            var hi = Math.Min(sorted.Length - 1, lo + 1);
            var frac = pos - lo;
            return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
        }

        private static byte[] ThresholdBinary(byte[] src, double threshold, bool invert)
        {
            var dst = new byte[src.Length];
            if (!invert)
            {
                for (var i = 0; i < src.Length; i++)
                    dst[i] = src[i] > threshold ? (byte)255 : (byte)0;
            }
            else
            {
                for (var i = 0; i < src.Length; i++)
                    dst[i] = src[i] > threshold ? (byte)0 : (byte)255;
            }
            return dst;
        }

        private static int MedianInt(int[] values)
        {
            Array.Sort(values);
            var mid = values.Length / 2;
            return (values.Length & 1) == 0
                ? (int)Math.Round((values[mid - 1] + values[mid]) * 0.5)
                : values[mid];
        }
    }
}
