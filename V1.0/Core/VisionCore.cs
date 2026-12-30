using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace FusionDesk;

public sealed record VisionResult(Reading Reading, OcrText[][] Candidates);

/// <summary>只处理调用者传入的五个单行文字区域，不读取进程或连接网络。</summary>
public sealed class VisionCore : IDisposable
{
    private readonly Catalog catalog;
    private readonly Lazy<LineRecognizer> engine = new(() => new LineRecognizer());
    public VisionCore(Catalog catalog) => this.catalog = catalog;

    public VisionResult Read(Bitmap[] fields, CancellationToken token = default, bool recognizeWeapons = true)
    {
        if (fields.Length != 5) throw new ArgumentException("请提供五个识别区域。");
        var watch = Stopwatch.StartNew();
        token.ThrowIfCancellationRequested();
        var lines = engine.Value.Read(recognizeWeapons ? fields : [fields[0]], false, token);
        var options = lines.Select(t => new[] { t }).ToArray();
        if (!recognizeWeapons)
            options = [options[0], [], [], [], []];
        var first = NameMatcher.Resolve(catalog, options, 0);
        // 对低置信度或未命中的区域再做一次亮度归一化和反色。
        var retry = Enumerable.Range(0, lines.Length).Where(i =>
            first.Fields[i].Match == null || lines[i].Confidence < .87).ToArray();
        if (retry.Length > 0)
        {
            token.ThrowIfCancellationRequested();
            var more = engine.Value.Read(retry.Select(i => fields[i]).ToArray(), true, token);
            for (int j = 0; j < retry.Length; j++) options[retry[j]] = [lines[retry[j]], more[j]];
        }
        token.ThrowIfCancellationRequested();
        return new VisionResult(NameMatcher.Resolve(catalog, options, watch.ElapsedMilliseconds), options);
    }

    public void Dispose()
    {
        if (engine.IsValueCreated) engine.Value.Dispose();
    }
}

internal sealed class LineRecognizer : IDisposable
{
    private const int Height = 48, Width = 320;
    private readonly InferenceSession session;
    private readonly string inputName;
    private readonly string[] chars;

    internal LineRecognizer()
    {
        using var source = typeof(LineRecognizer).Assembly.GetManifestResourceStream("Fusion.Recognizer")
            ?? throw new InvalidDataException("未找到 OCR 模型。");
        using var memory = new MemoryStream();
        source.CopyTo(memory);
        using var settings = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 3, 1, 4),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
        };
        session = new InferenceSession(memory.ToArray(), settings);
        inputName = session.InputMetadata.Keys.First();
        string alphabet = session.ModelMetadata.CustomMetadataMap["character"];
        chars = ["", .. alphabet.Replace("\r", "").Split('\n'), " "];
    }

    public OcrText[] Read(Bitmap[] images, bool enhanced, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var output = Enumerable.Repeat(new OcrText("", 0), images.Length).ToArray();
        var data = new float[images.Length * 3 * Width * Height];
        var active = new List<int>();
        for (int i = 0; i < images.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (Prepare(images[i], enhanced, data, active.Count * 3 * Width * Height)) active.Add(i);
        }
        if (active.Count == 0) return output;
        var tensor = new DenseTensor<float>(data.AsMemory(0, active.Count * 3 * Width * Height),
            [active.Count, 3, Height, Width]);
        var input = NamedOnnxValue.CreateFromTensor(inputName, tensor);
        using var results = session.Run([input]);
        var predictions = results.First().AsTensor<float>();
        var shape = predictions.Dimensions;
        if (shape.Length != 3 || shape[0] != active.Count || shape[2] != chars.Length)
            throw new InvalidDataException($"OCR 输出与内置字典不匹配，输出 {string.Join("×", shape.ToArray())}，字典 {chars.Length}。");
        var scores = predictions is DenseTensor<float> dense ? dense.Buffer.Span : predictions.ToArray().AsSpan();
        for (int row = 0; row < active.Count; row++)
            output[active[row]] = Decode(scores.Slice(row * shape[1] * shape[2], shape[1] * shape[2]), shape[1]);
        return output;
    }

    // PP-OCRv4 的 CTC 解码。空白符用于分隔两个相邻的相同字符。
    private OcrText Decode(ReadOnlySpan<float> values, int steps)
    {
        var text = new StringBuilder();
        double score = 0;
        int count = 0, previous = -1;
        for (int t = 0; t < steps; ++t)
        {
            var row = values.Slice(t * chars.Length, chars.Length);
            int best = 0;
            for (int j = 1; j < row.Length; j++) if (row[j] > row[best]) best = j;
            if (best != 0 && best != previous)
            {
                text.Append(chars[best]);
                score += row[best];
                count++;
            }
            previous = best;
        }
        return new(text.ToString().Trim(), count == 0 ? 0 : score / count);
    }

    private static bool Prepare(Bitmap image, bool enhanced, float[] tensor, int offset)
    {
        int w = Math.Clamp((int)Math.Ceiling(image.Width * (double)Height / image.Height), 8, Width);
        using var resized = new Bitmap(w, Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(resized))
        using (var wrap = new ImageAttributes())
        {
            wrap.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(image, new Rectangle(0, 0, w, Height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, wrap);
        }
        var bits = resized.LockBits(new Rectangle(0, 0, w, Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        int stride = bits.Stride;
        byte[] pixels = new byte[stride * Height];
        try { Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length); }
        finally { resized.UnlockBits(bits); }
        int min = 255, max = 0, sum = 0;
        int Light(int k) => (pixels[k] * 29 + pixels[k + 1] * 150 + pixels[k + 2] * 77) >> 8;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < w; x++)
            {
                int value = Light(y * stride + x * 3);
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                sum += value;
            }
        if (max - min < 12) return false;
        bool invert = sum * 2 < (max + min) * w * Height;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * stride + x * 3, dest = offset + y * Width + x;
                if (enhanced)
                {
                    float gray = (Light(p) - min) / (float)(max - min);
                    float v = Math.Clamp(((invert ? 1 - gray : gray) - .45f) * 3.4f, -1, 1);
                    for (int c = 0; c < 3; c++) tensor[dest + c * Height * Width] = v;
                }
                else
                    for (int c = 0; c < 3; c++) tensor[dest + c * Height * Width] = pixels[p + c] / 127.5f - 1;
            }
        return true;
    }

    public void Dispose() => session.Dispose();
}
