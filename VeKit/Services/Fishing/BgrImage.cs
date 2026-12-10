using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VeKit.Services.Fishing
{
    public sealed class BgrImage
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Data { get; }

        public BgrImage(int width, int height, byte[] data)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (data.Length < width * height * 3)
                throw new ArgumentException("图像缓冲区长度不足。", nameof(data));

            Width = width;
            Height = height;
            Data = data;
        }

        public static BgrImage FromEncodedBytes(byte[] encoded)
        {
            if (encoded is null || encoded.Length == 0)
                throw new ArgumentException("编码图像数据为空。", nameof(encoded));

            using var ms = new MemoryStream(encoded, writable: false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            return FromBitmapSource(frame);
        }

        public static BgrImage FromFile(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"找不到图像文件：{path}", path);

            var bytes = File.ReadAllBytes(path);
            return FromEncodedBytes(bytes);
        }

        public static BgrImage FromBitmapSource(BitmapSource source)
        {
            BitmapSource bgrSource = source.Format == PixelFormats.Bgr24
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);

            var width = bgrSource.PixelWidth;
            var height = bgrSource.PixelHeight;
            var stride = width * 3;
            var buffer = new byte[height * stride];
            bgrSource.CopyPixels(buffer, stride, 0);
            return new BgrImage(width, height, buffer);
        }

        public BgrImage ResizeBilinear(int targetWidth, int targetHeight)
        {
            if (targetWidth <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
            if (targetHeight <= 0) throw new ArgumentOutOfRangeException(nameof(targetHeight));

            if (Width == targetWidth && Height == targetHeight)
                return this;

            var dst = new byte[targetWidth * targetHeight * 3];
            var src = Data;
            var srcW = Width;
            var srcH = Height;
            var scaleX = (double)srcW / targetWidth;
            var scaleY = (double)srcH / targetHeight;

            var x0Arr = new int[targetWidth];
            var x1Arr = new int[targetWidth];
            var fxArr = new float[targetWidth];

            for (var x = 0; x < targetWidth; x++)
            {
                var sx = (x + 0.5) * scaleX - 0.5;
                var ix = (int)Math.Floor(sx);
                var fx = (float)(sx - ix);
                if (ix < 0) { ix = 0; fx = 0f; }
                var ix1 = ix + 1;
                if (ix1 >= srcW) { ix = srcW - 1; ix1 = srcW - 1; fx = 0f; }
                x0Arr[x] = ix * 3;
                x1Arr[x] = ix1 * 3;
                fxArr[x] = fx;
            }

            var srcStride = srcW * 3;
            for (var y = 0; y < targetHeight; y++)
            {
                var sy = (y + 0.5) * scaleY - 0.5;
                var iy = (int)Math.Floor(sy);
                var fy = (float)(sy - iy);
                if (iy < 0) { iy = 0; fy = 0f; }
                var iy1 = iy + 1;
                if (iy1 >= srcH) { iy = srcH - 1; iy1 = srcH - 1; fy = 0f; }

                var row0 = iy * srcStride;
                var row1 = iy1 * srcStride;
                var dstRow = y * targetWidth * 3;
                var wy0 = 1f - fy;
                var wy1 = fy;

                for (var x = 0; x < targetWidth; x++)
                {
                    var ox0 = x0Arr[x];
                    var ox1 = x1Arr[x];
                    var wx1 = fxArr[x];
                    var wx0 = 1f - wx1;

                    var p00 = row0 + ox0;
                    var p01 = row0 + ox1;
                    var p10 = row1 + ox0;
                    var p11 = row1 + ox1;

                    var w00 = wx0 * wy0;
                    var w01 = wx1 * wy0;
                    var w10 = wx0 * wy1;
                    var w11 = wx1 * wy1;

                    var d = dstRow + x * 3;
                    dst[d] = (byte)Math.Clamp((int)(src[p00] * w00 + src[p01] * w01 + src[p10] * w10 + src[p11] * w11 + 0.5f), 0, 255);
                    dst[d + 1] = (byte)Math.Clamp((int)(src[p00 + 1] * w00 + src[p01 + 1] * w01 + src[p10 + 1] * w10 + src[p11 + 1] * w11 + 0.5f), 0, 255);
                    dst[d + 2] = (byte)Math.Clamp((int)(src[p00 + 2] * w00 + src[p01 + 2] * w01 + src[p10 + 2] * w10 + src[p11 + 2] * w11 + 0.5f), 0, 255);
                }
            }

            return new BgrImage(targetWidth, targetHeight, dst);
        }

        public GrayImage ToGrayscale()
        {
            var len = Width * Height;
            var gray = new byte[len];
            var src = Data;
            for (int i = 0, p = 0; i < len; i++, p += 3)
            {
                // OpenCV exact BGR -> Gray weights: 0.114*B + 0.587*G + 0.299*R
                var v = (src[p] * 114 + src[p + 1] * 587 + src[p + 2] * 299 + 500) / 1000;
                gray[i] = (byte)v;
            }
            return new GrayImage(Width, Height, gray);
        }

        public static void BgrToHsv(byte b, byte g, byte r, out byte h, out byte s, out byte v)
        {
            var max = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
            var min = r <= g ? (r <= b ? r : b) : (g <= b ? g : b);
            v = max;
            var delta = max - min;
            if (max == 0 || delta == 0)
            {
                s = 0;
                h = 0;
                return;
            }

            s = (byte)((255 * delta + (max >> 1)) / max);

            double hDeg;
            if (max == r)
                hDeg = 60.0 * (g - b) / delta;
            else if (max == g)
                hDeg = 120.0 + 60.0 * (b - r) / delta;
            else
                hDeg = 240.0 + 60.0 * (r - g) / delta;

            if (hDeg < 0)
                hDeg += 360.0;

            var hInt = (int)Math.Round(hDeg * 0.5);
            if (hInt >= 180)
                hInt -= 180;
            h = (byte)Math.Clamp(hInt, 0, 179);
        }
    }

    public sealed class GrayImage
    {
        private readonly object _pyramidSync = new();
        private float[]? _floatData;
        private GrayImage? _down2;
        private GrayImage? _down8;

        public int Width { get; }
        public int Height { get; }
        public byte[] Data { get; }

        public GrayImage(int width, int height, byte[] data)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (data.Length < width * height)
                throw new ArgumentException("灰度图像缓冲区长度不足。", nameof(data));

            Width = width;
            Height = height;
            Data = data;
        }

        public static GrayImage FromFile(string path)
            => BgrImage.FromFile(path).ToGrayscale();

        public float[] GetFloatData()
        {
            var existing = _floatData;
            if (existing is not null)
                return existing;

            var result = new float[Width * Height];
            var src = Data;
            for (var i = 0; i < result.Length; i++)
                result[i] = src[i];

            _floatData = result;
            return result;
        }

        public GrayImage GetDownsampled(int factor)
        {
            if (factor == 1) return this;
            lock (_pyramidSync)
            {
                if (factor == 2)
                    return _down2 ??= DownsampleBox(2);
                if (factor == 8)
                    return _down8 ??= DownsampleBox(8);
            }

            return DownsampleBox(factor);
        }

        public GrayImage DownsampleBox(int factor)
        {
            var nw = Math.Max(1, Width / factor);
            var nh = Math.Max(1, Height / factor);
            var dst = new byte[nw * nh];
            var area = factor * factor;
            var half = area / 2;

            for (var y = 0; y < nh; y++)
            {
                var sy0 = y * factor;
                var dstRow = y * nw;
                for (var x = 0; x < nw; x++)
                {
                    var sx0 = x * factor;
                    var sum = 0;
                    for (var dy = 0; dy < factor; dy++)
                    {
                        var srcRow = (sy0 + dy) * Width + sx0;
                        for (var dx = 0; dx < factor; dx++)
                            sum += Data[srcRow + dx];
                    }
                    dst[dstRow + x] = (byte)((sum + half) / area);
                }
            }

            return new GrayImage(nw, nh, dst);
        }
    }

    public sealed class TemplatePyramid
    {
        public GrayImage Full { get; }
        public PreparedTemplate Level1 { get; }
        public PreparedTemplate? Level2 { get; }
        public PreparedTemplate? Level8 { get; }

        public TemplatePyramid(GrayImage template)
        {
            Full = template ?? throw new ArgumentNullException(nameof(template));
            Level1 = new PreparedTemplate(template);

            if (template.Width >= 24 && template.Height >= 24)
                Level2 = new PreparedTemplate(template.DownsampleBox(2));

            if (template.Width >= 64 && template.Height >= 64)
                Level8 = new PreparedTemplate(template.DownsampleBox(8));
        }

        public float MatchMaxScore(GrayImage haystack)
        {
            if (haystack.Width < Full.Width || haystack.Height < Full.Height)
                return 0f;

            if (Level8 is not null && Level2 is not null && haystack.Width >= 256 && haystack.Height >= 256)
            {
                var hay8 = haystack.GetDownsampled(8);
                if (hay8.Width >= Level8.Width && hay8.Height >= Level8.Height)
                {
                    var coarsePeaks = MatchTopPeaks(hay8, Level8, topK: 10);
                    if (coarsePeaks.Count == 0)
                        return 0f;

                    var hay2 = haystack.GetDownsampled(2);
                    var midPeaks = new List<(float Score, int X, int Y)>(coarsePeaks.Count);
                    foreach (var (_, cx, cy) in coarsePeaks)
                    {
                        var best2 = MatchInWindow(hay2, Level2, cx * 4, cy * 4, radius: 5);
                        midPeaks.Add(best2);
                    }
                    midPeaks.Sort((a, b) => b.Score.CompareTo(a.Score));

                    var bestFull = -1f;
                    var refineCount = Math.Min(3, midPeaks.Count);
                    for (var i = 0; i < refineCount; i++)
                    {
                        var (_, mx, my) = midPeaks[i];
                        var (score, _, _) = MatchInWindow(haystack, Level1, mx * 2, my * 2, radius: 3);
                        if (score > bestFull)
                            bestFull = score;
                    }

                    return bestFull < 0f ? 0f : bestFull;
                }
            }

            return MatchExhaustive(haystack, Level1);
        }

        private static List<(float Score, int X, int Y)> MatchTopPeaks(GrayImage haystack, PreparedTemplate tpl, int topK)
        {
            var hayData = haystack.GetFloatData();
            var maxX = haystack.Width - tpl.Width;
            var maxY = haystack.Height - tpl.Height;
            var scores = new List<(float Score, int X, int Y)>(Math.Min(1024, (maxX + 1) * (maxY + 1)));

            for (var y = 0; y <= maxY; y++)
            {
                for (var x = 0; x <= maxX; x++)
                {
                    var s = ComputeNccAt(hayData, haystack.Width, x, y, tpl);
                    scores.Add((s, x, y));
                }
            }

            scores.Sort((a, b) => b.Score.CompareTo(a.Score));

            var minSepX = Math.Max(2, tpl.Width / 3);
            var minSepY = Math.Max(2, tpl.Height / 3);
            var selected = new List<(float Score, int X, int Y)>(topK);
            foreach (var item in scores)
            {
                var tooClose = false;
                for (var i = 0; i < selected.Count; i++)
                {
                    if (Math.Abs(item.X - selected[i].X) <= minSepX
                        && Math.Abs(item.Y - selected[i].Y) <= minSepY)
                    {
                        tooClose = true;
                        break;
                    }
                }

                if (!tooClose)
                {
                    selected.Add(item);
                    if (selected.Count >= topK)
                        break;
                }
            }

            return selected;
        }

        private static (float Score, int X, int Y) MatchInWindow(
            GrayImage haystack,
            PreparedTemplate tpl,
            int centerX,
            int centerY,
            int radius)
        {
            var hayData = haystack.GetFloatData();
            var maxX = haystack.Width - tpl.Width;
            var maxY = haystack.Height - tpl.Height;
            var x0 = Math.Clamp(centerX - radius, 0, maxX);
            var x1 = Math.Clamp(centerX + radius, 0, maxX);
            var y0 = Math.Clamp(centerY - radius, 0, maxY);
            var y1 = Math.Clamp(centerY + radius, 0, maxY);

            var bestScore = -1f;
            var bestX = x0;
            var bestY = y0;
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    var s = ComputeNccAt(hayData, haystack.Width, x, y, tpl);
                    if (s > bestScore)
                    {
                        bestScore = s;
                        bestX = x;
                        bestY = y;
                    }
                }
            }

            return (bestScore, bestX, bestY);
        }

        private static float MatchExhaustive(GrayImage haystack, PreparedTemplate tpl)
        {
            var hayData = haystack.GetFloatData();
            var maxX = haystack.Width - tpl.Width;
            var maxY = haystack.Height - tpl.Height;
            var best = -1f;
            for (var y = 0; y <= maxY; y++)
            {
                for (var x = 0; x <= maxX; x++)
                {
                    var s = ComputeNccAt(hayData, haystack.Width, x, y, tpl);
                    if (s > best)
                        best = s;
                }
            }

            return best < 0f ? 0f : best;
        }

        private static float ComputeNccAt(float[] hay, int hayWidth, int ox, int oy, PreparedTemplate tpl)
        {
            if (tpl.Energy <= 1e-9)
                return 0f;

            var tw = tpl.Width;
            var th = tpl.Height;
            var tZero = tpl.ZeroMean;
            var vecLen = Vector<float>.Count;

            double dot = 0.0;
            double sumI = 0.0;
            double sumI2 = 0.0;

            for (var r = 0; r < th; r++)
            {
                var hOff = (oy + r) * hayWidth + ox;
                var tOff = r * tw;
                var c = 0;

                if (Vector.IsHardwareAccelerated && tw >= vecLen)
                {
                    var vDot = Vector<float>.Zero;
                    var vSum = Vector<float>.Zero;
                    var vSum2 = Vector<float>.Zero;
                    var limit = tw - vecLen;
                    for (; c <= limit; c += vecLen)
                    {
                        var vh = new Vector<float>(hay, hOff + c);
                        var vt = new Vector<float>(tZero, tOff + c);
                        vDot += vh * vt;
                        vSum += vh;
                        vSum2 += vh * vh;
                    }

                    dot += Vector.Sum(vDot);
                    sumI += Vector.Sum(vSum);
                    sumI2 += Vector.Sum(vSum2);
                }

                for (; c < tw; c++)
                {
                    var hv = hay[hOff + c];
                    dot += hv * tZero[tOff + c];
                    sumI += hv;
                    sumI2 += hv * hv;
                }
            }

            var n = (double)(tw * th);
            var varI = sumI2 - (sumI * sumI) / n;
            if (varI <= 1e-9)
                return 0f;

            var denom = Math.Sqrt(varI * tpl.Energy);
            if (denom <= 1e-9)
                return 0f;

            return (float)(dot / denom);
        }
    }

    public sealed class PreparedTemplate
    {
        public int Width { get; }
        public int Height { get; }
        public float[] ZeroMean { get; }
        public double Energy { get; }

        public PreparedTemplate(GrayImage img)
        {
            Width = img.Width;
            Height = img.Height;
            var count = Width * Height;
            ZeroMean = new float[count];

            double sum = 0.0;
            for (var i = 0; i < count; i++)
                sum += img.Data[i];
            var mean = (float)(sum / count);

            double energy = 0.0;
            for (var i = 0; i < count; i++)
            {
                var d = img.Data[i] - mean;
                ZeroMean[i] = d;
                energy += d * d;
            }
            Energy = energy;
        }
    }

    public static class ImageMath
    {
        public static float ComputeSameSizeNcc(float[] a, float[] bZeroMean, double bEnergy)
        {
            if (bEnergy <= 1e-9 || a.Length != bZeroMean.Length || a.Length == 0)
                return 0f;

            var len = a.Length;
            var vecLen = Vector<float>.Count;
            double dot = 0.0;
            double sumA = 0.0;
            double sumA2 = 0.0;
            var i = 0;

            if (Vector.IsHardwareAccelerated && len >= vecLen)
            {
                var vDot = Vector<float>.Zero;
                var vSum = Vector<float>.Zero;
                var vSum2 = Vector<float>.Zero;
                var limit = len - vecLen;
                for (; i <= limit; i += vecLen)
                {
                    var va = new Vector<float>(a, i);
                    var vb = new Vector<float>(bZeroMean, i);
                    vDot += va * vb;
                    vSum += va;
                    vSum2 += va * va;
                }
                dot = Vector.Sum(vDot);
                sumA = Vector.Sum(vSum);
                sumA2 = Vector.Sum(vSum2);
            }

            for (; i < len; i++)
            {
                var av = a[i];
                dot += av * bZeroMean[i];
                sumA += av;
                sumA2 += av * av;
            }

            var varA = sumA2 - (sumA * sumA) / len;
            if (varA <= 1e-9)
                return 0f;

            var denom = Math.Sqrt(varA * bEnergy);
            return denom <= 1e-9 ? 0f : (float)(dot / denom);
        }

        public static float[] ResizeAreaNormalized(byte[] src, int srcW, int srcH, int dstW, int dstH)
        {
            var dst = new float[dstW * dstH];
            var scaleX = (double)srcW / dstW;
            var scaleY = (double)srcH / dstH;

            for (var dy = 0; dy < dstH; dy++)
            {
                var sy0 = dy * scaleY;
                var sy1 = (dy + 1) * scaleY;
                var iy0 = Math.Clamp((int)Math.Floor(sy0), 0, srcH - 1);
                var iy1 = Math.Clamp((int)Math.Ceiling(sy1), iy0 + 1, srcH);

                for (var dx = 0; dx < dstW; dx++)
                {
                    var sx0 = dx * scaleX;
                    var sx1 = (dx + 1) * scaleX;
                    var ix0 = Math.Clamp((int)Math.Floor(sx0), 0, srcW - 1);
                    var ix1 = Math.Clamp((int)Math.Ceiling(sx1), ix0 + 1, srcW);

                    double sum = 0.0;
                    double weightSum = 0.0;
                    for (var y = iy0; y < iy1; y++)
                    {
                        var wy = Math.Min(y + 1.0, sy1) - Math.Max(y, sy0);
                        if (wy <= 0.0) continue;
                        var rowOff = y * srcW;
                        for (var x = ix0; x < ix1; x++)
                        {
                            var wx = Math.Min(x + 1.0, sx1) - Math.Max(x, sx0);
                            if (wx <= 0.0) continue;
                            var w = wx * wy;
                            sum += src[rowOff + x] * w;
                            weightSum += w;
                        }
                    }

                    dst[dy * dstW + dx] = weightSum > 0.0 ? (float)(sum / (weightSum * 255.0)) : 0f;
                }
            }

            return dst;
        }

        public static (byte[] Data, int[] Shape) LoadNpyUInt8(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"找不到字形模板文件：{path}", path);

            var raw = File.ReadAllBytes(path);
            if (raw.Length < 10
                || raw[0] != 0x93
                || raw[1] != (byte)'N'
                || raw[2] != (byte)'U'
                || raw[3] != (byte)'M'
                || raw[4] != (byte)'P'
                || raw[5] != (byte)'Y')
            {
                throw new InvalidDataException($"无效的 NPY 文件头：{path}");
            }

            var major = raw[6];
            int headerLen;
            int headerOffset;
            if (major == 1)
            {
                headerLen = BitConverter.ToUInt16(raw, 8);
                headerOffset = 10;
            }
            else if (major == 2)
            {
                headerLen = (int)BitConverter.ToUInt32(raw, 8);
                headerOffset = 12;
            }
            else
            {
                throw new NotSupportedException($"不支持的 NPY 版本：{major}.{raw[7]}");
            }

            var headerText = Encoding.ASCII.GetString(raw, headerOffset, headerLen);
            if (!headerText.Contains("|u1", StringComparison.Ordinal)
                && !headerText.Contains("uint8", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"NPY 数据类型非 uint8：{headerText}");
            }

            var shapeMatch = Regex.Match(headerText, @"'shape'\s*:\s*\(([^)]*)\)");
            if (!shapeMatch.Success)
                throw new InvalidDataException($"无法解析 NPY shape：{headerText}");

            var dimParts = shapeMatch.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var shape = new int[dimParts.Length];
            var total = 1;
            for (var i = 0; i < dimParts.Length; i++)
            {
                shape[i] = int.Parse(dimParts[i], System.Globalization.CultureInfo.InvariantCulture);
                total *= shape[i];
            }

            var dataOffset = headerOffset + headerLen;
            if (raw.Length < dataOffset + total)
                throw new InvalidDataException($"NPY 数据长度不足：需要 {total}，实际 {raw.Length - dataOffset}");

            var data = new byte[total];
            Buffer.BlockCopy(raw, dataOffset, data, 0, total);
            return (data, shape);
        }
    }
}
