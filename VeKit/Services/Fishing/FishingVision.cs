using System;
using System.Collections.Generic;
using System.IO;
using VeKit.Models;

namespace VeKit.Services.Fishing
{
    public sealed class FishingTemplates
    {
        public TemplatePyramid Cast { get; }
        public TemplatePyramid Start2 { get; }
        public TemplatePyramid Start3 { get; }
        public TemplatePyramid Again { get; }

        private FishingTemplates(
            TemplatePyramid cast,
            TemplatePyramid start2,
            TemplatePyramid start3,
            TemplatePyramid again)
        {
            Cast = cast;
            Start2 = start2;
            Start3 = start3;
            Again = again;
        }

        public static FishingTemplates LoadFromDirectory(string fishingAssetsDirectory)
        {
            if (string.IsNullOrWhiteSpace(fishingAssetsDirectory))
                throw new ArgumentException("模板目录不能为空。", nameof(fishingAssetsDirectory));

            TemplatePyramid Load(string fileName)
            {
                var fullPath = Path.Combine(fishingAssetsDirectory, fileName);
                if (!File.Exists(fullPath))
                    throw new FileNotFoundException($"缺少钓鱼模板文件：{fullPath}", fullPath);

                return new TemplatePyramid(GrayImage.FromFile(fullPath));
            }

            return new FishingTemplates(
                Load("cast.png"),
                Load("start2.png"),
                Load("start3.png"),
                Load("again.png"));
        }
    }

    public static class FishingVision
    {
        public const int ReferenceWidth = 1600;
        public const int ReferenceHeight = 900;

        public const int BarX0 = 458;
        public const int BarX1 = 1102;
        public const int BarMid0 = 78;
        public const int BarMid1 = 98;
        public const int BarMinRun = 40;
        public const int BarGapTolerance = 25;

        /// <summary>
        /// Reads the force bar right-edge x coordinate in 1600x900 reference space, or null when no bar is visible.
        /// Exact port of bot.py:bar_state(img).
        /// </summary>
        public static int? AnalyzeBarState(BgrImage frame)
        {
            if (frame is null) throw new ArgumentNullException(nameof(frame));
            if (frame.Width < BarX1 || frame.Height < BarMid1)
                return null;

            const int stripW = BarX1 - BarX0;
            const int stripH = BarMid1 - BarMid0;
            var src = frame.Data;
            var stride = frame.Width * 3;

            var colV = new byte[stripH];
            var colS = new byte[stripH];
            var bits = new bool[stripW];

            for (var x = 0; x < stripW; x++)
            {
                var imgX = BarX0 + x;
                for (var y = 0; y < stripH; y++)
                {
                    var off = (BarMid0 + y) * stride + imgX * 3;
                    BgrImage.BgrToHsv(src[off], src[off + 1], src[off + 2], out _, out var s, out var v);
                    colS[y] = s;
                    colV[y] = v;
                }

                var medV = Median20(colV);
                var medS = Median20(colS);
                bits[x] = medV > 150.0 && medS > 85.0;
            }

            var best = 0;
            var cur = 0;
            var start = 0;
            var bestStart = 0;
            for (var i = 0; i < stripW; i++)
            {
                if (bits[i])
                {
                    if (cur == 0) start = i;
                    cur++;
                    if (cur > best)
                    {
                        best = cur;
                        bestStart = start;
                    }
                }
                else
                {
                    cur = 0;
                }
            }

            if (best < BarMinRun)
                return null;

            var last = bestStart + best - 1;
            var gap = 0;
            for (var i = bestStart + best; i < stripW; i++)
            {
                if (bits[i])
                {
                    last = i;
                    gap = 0;
                }
                else
                {
                    gap++;
                    if (gap > BarGapTolerance)
                        break;
                }
            }

            return last + BarX0;
        }

        /// <summary>
        /// Computes the cream-colored ratio used to detect whether the bait panel is open.
        /// Exact port of bot.py:cream_ratio(img).
        /// </summary>
        public static double ComputeCreamRatio(BgrImage frame)
        {
            if (frame is null) throw new ArgumentNullException(nameof(frame));

            var w = frame.Width;
            var h = frame.Height;
            var src = frame.Data;
            var startY = Math.Min(80, h);
            long count = 0;

            for (var y = startY; y < h; y++)
            {
                var rowOff = y * w * 3;
                for (var x = 0; x < w; x++)
                {
                    var off = rowOff + x * 3;
                    BgrImage.BgrToHsv(src[off], src[off + 1], src[off + 2], out var hv, out var sv, out var vv);
                    if (hv >= 15 && hv <= 40 && sv >= 15 && sv <= 95 && vv >= 140)
                        count++;
                }
            }

            return (double)count / ((long)w * h);
        }

        /// <summary>
        /// Finds the topmost clickable golden "使用" button in the bait panel, skipping "使用中".
        /// Exact port of bot.py:find_use_button(img).
        /// </summary>
        public static FishingPoint? FindUseButton(BgrImage frame)
        {
            if (frame is null) throw new ArgumentNullException(nameof(frame));

            var w = frame.Width;
            var h = frame.Height;
            var src = frame.Data;

            // Restrict to ROI around x in [850, 1350] with margin for 7x7 closing while keeping exact results
            var roiX0 = Math.Clamp(850, 0, w);
            var roiX1 = Math.Clamp(1350, roiX0, w);
            var rw = roiX1 - roiX0;
            if (rw <= 0)
                return null;

            var mask = new byte[rw * h];
            for (var y = 0; y < h; y++)
            {
                var srcRow = y * w * 3;
                var dstRow = y * rw;
                for (var x = 0; x < rw; x++)
                {
                    var off = srcRow + (roiX0 + x) * 3;
                    BgrImage.BgrToHsv(src[off], src[off + 1], src[off + 2], out var hv, out var sv, out var vv);
                    if (hv >= 8 && hv <= 38 && sv >= 110 && vv >= 140)
                        mask[dstRow + x] = 1;
                }
            }

            var closed = MorphClose7x7(mask, rw, h);
            var visited = new byte[rw * h];
            var queue = new Queue<int>(2048);
            var candidates = new List<(int Cy, int Cx)>();

            for (var y = 0; y < h; y++)
            {
                var rowOff = y * rw;
                for (var x = 0; x < rw; x++)
                {
                    var idx = rowOff + x;
                    if (closed[idx] == 0 || visited[idx] != 0)
                        continue;

                    visited[idx] = 1;
                    queue.Enqueue(idx);

                    var minX = x;
                    var maxX = x;
                    var minY = y;
                    var maxY = y;
                    long sumX = 0;
                    long sumY = 0;
                    var area = 0;

                    while (queue.Count > 0)
                    {
                        var cur = queue.Dequeue();
                        var cy = cur / rw;
                        var cx = cur - cy * rw;

                        if (cx < minX) minX = cx;
                        if (cx > maxX) maxX = cx;
                        if (cy < minY) minY = cy;
                        if (cy > maxY) maxY = cy;
                        sumX += cx;
                        sumY += cy;
                        area++;

                        for (var dy = -1; dy <= 1; dy++)
                        {
                            var ny = cy + dy;
                            if (ny < 0 || ny >= h) continue;
                            var nRow = ny * rw;
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dy == 0) continue;
                                var nx = cx + dx;
                                if (nx < 0 || nx >= rw) continue;
                                var nIdx = nRow + nx;
                                if (closed[nIdx] != 0 && visited[nIdx] == 0)
                                {
                                    visited[nIdx] = 1;
                                    queue.Enqueue(nIdx);
                                }
                            }
                        }
                    }

                    var bw = maxX - minX + 1;
                    var bh = maxY - minY + 1;
                    var centroidX = roiX0 + (double)sumX / area;
                    var centroidY = (double)sumY / area;

                    if (area > 5000 && bw > 140 && bw < 250 && bh > 40 && bh < 100 && centroidX > 950 && centroidX < 1250)
                    {
                        candidates.Add(((int)centroidY, (int)centroidX));
                    }
                }
            }

            if (candidates.Count == 0)
                return null;

            candidates.Sort((a, b) => a.Cy != b.Cy ? a.Cy.CompareTo(b.Cy) : a.Cx.CompareTo(b.Cx));
            return new FishingPoint(candidates[0].Cx, candidates[0].Cy);
        }

        public static bool ShouldPause(int fill, int highPx, int lowPx)
            => fill > lowPx && fill >= highPx;

        public static bool IsSettle(GrayImage gray, FishingTemplates templates, double threshold)
            => templates.Again.MatchMaxScore(gray) >= threshold;

        public static bool IsIdle(GrayImage gray, FishingTemplates templates, double threshold)
        {
            var sCast = templates.Cast.MatchMaxScore(gray);
            if (sCast >= threshold) return true;
            var sStart2 = templates.Start2.MatchMaxScore(gray);
            if (sStart2 >= threshold) return true;
            var sStart3 = templates.Start3.MatchMaxScore(gray);
            return sStart3 >= threshold;
        }

        private static double Median20(byte[] arr)
        {
            Array.Sort(arr);
            var mid = arr.Length / 2;
            return (arr.Length & 1) == 0
                ? (arr[mid - 1] + arr[mid]) * 0.5
                : arr[mid];
        }

        private static byte[] MorphClose7x7(byte[] mask, int w, int h)
        {
            var dilated = DilateBox(mask, w, h, radius: 3);
            return ErodeBox(dilated, w, h, radius: 3);
        }

        private static byte[] DilateBox(byte[] src, int w, int h, int radius)
        {
            var tmp = new byte[w * h];
            for (var y = 0; y < h; y++)
            {
                var row = y * w;
                var count = 0;
                for (var x = 0; x <= Math.Min(radius, w - 1); x++)
                    count += src[row + x];

                for (var x = 0; x < w; x++)
                {
                    tmp[row + x] = count > 0 ? (byte)1 : (byte)0;
                    var outX = x - radius;
                    if (outX >= 0) count -= src[row + outX];
                    var inX = x + radius + 1;
                    if (inX < w) count += src[row + inX];
                }
            }

            var dst = new byte[w * h];
            for (var x = 0; x < w; x++)
            {
                var count = 0;
                for (var y = 0; y <= Math.Min(radius, h - 1); y++)
                    count += tmp[y * w + x];

                for (var y = 0; y < h; y++)
                {
                    dst[y * w + x] = count > 0 ? (byte)1 : (byte)0;
                    var outY = y - radius;
                    if (outY >= 0) count -= tmp[outY * w + x];
                    var inY = y + radius + 1;
                    if (inY < h) count += tmp[inY * w + x];
                }
            }

            return dst;
        }

        private static byte[] ErodeBox(byte[] src, int w, int h, int radius)
        {
            var tmp = new byte[w * h];
            for (var y = 0; y < h; y++)
            {
                var row = y * w;
                var zeros = 0;
                var left = 0;
                var right = Math.Min(radius, w - 1);
                for (var x = left; x <= right; x++)
                    if (src[row + x] == 0) zeros++;

                for (var x = 0; x < w; x++)
                {
                    tmp[row + x] = zeros == 0 ? (byte)1 : (byte)0;
                    var outX = x - radius;
                    if (outX >= 0 && src[row + outX] == 0) zeros--;
                    var inX = x + radius + 1;
                    if (inX < w && src[row + inX] == 0) zeros++;
                }
            }

            var dst = new byte[w * h];
            for (var x = 0; x < w; x++)
            {
                var zeros = 0;
                for (var y = 0; y <= Math.Min(radius, h - 1); y++)
                    if (tmp[y * w + x] == 0) zeros++;

                for (var y = 0; y < h; y++)
                {
                    dst[y * w + x] = zeros == 0 ? (byte)1 : (byte)0;
                    var outY = y - radius;
                    if (outY >= 0 && tmp[outY * w + x] == 0) zeros--;
                    var inY = y + radius + 1;
                    if (inY < h && tmp[inY * w + x] == 0) zeros++;
                }
            }

            return dst;
        }
    }
}
