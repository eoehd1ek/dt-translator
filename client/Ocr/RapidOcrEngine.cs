using System.IO;
using DeadlyTrickTranslator.Capture;
using DeadlyTrickTranslator.Core;
using RapidOcrNet;
using SkiaSharp;

namespace DeadlyTrickTranslator.Ocr;

internal sealed class RapidOcrEngine : IDisposable
{
    private const string KoreanRecModelPath = "models/v5/korean_PP-OCRv5_rec_mobile_infer.onnx";
    private const string KoreanKeysPath = "models/v5/ppocrv5_korean_dict.txt";

    private readonly Lazy<RapidOcr> _cjkLatinEngine = new(CreateCjkLatinEngine);
    private readonly Lazy<RapidOcr> _koreanEngine = new(CreateKoreanEngine);

    public OcrDetectedLine[] ReadLines(SKBitmap image, TranslationLanguage sourceLanguage, CancellationToken cancellationToken)
    {
        if (image.Width <= 0 || image.Height <= 0)
            return [];

        bool useKorean = sourceLanguage == TranslationLanguage.Korean;
        var engine = useKorean ? _koreanEngine.Value : _cjkLatinEngine.Value;
        var options = (useKorean ? RapidOcrOptions.Default : RapidOcrOptions.PPOCRv6) with { DoAngle = false };
        var result = engine.Detect(image, options, cancellationToken: cancellationToken);
        var lines = new List<OcrDetectedLine>(result.TextBlocks.Length);
        foreach (var block in result.TextBlocks)
        {
            var text = block.Text?.Trim();
            if (string.IsNullOrEmpty(text) || block.BoxPoints is not { Length: > 0 } points)
                continue;

            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
            foreach (var point in points)
            {
                if (point.X < minX) minX = point.X;
                if (point.X > maxX) maxX = point.X;
                if (point.Y < minY) minY = point.Y;
                if (point.Y > maxY) maxY = point.Y;
            }

            minX = Math.Clamp(minX, 0, image.Width);
            maxX = Math.Clamp(maxX, 0, image.Width);
            minY = Math.Clamp(minY, 0, image.Height);
            maxY = Math.Clamp(maxY, 0, image.Height);
            if (maxX <= minX || maxY <= minY)
                continue;

            var bounds = new NormalizedRect(
                (double)minX / image.Width,
                (double)minY / image.Height,
                (double)(maxX - minX) / image.Width,
                (double)(maxY - minY) / image.Height);
            lines.Add(new OcrDetectedLine(text, bounds));
        }

        return lines.ToArray();
    }

    private static RapidOcr CreateCjkLatinEngine()
    {
        var preset = RapidOcrModelSet.PPOCRv6Small;
        var models = preset with
        {
            DetModelPath = Resolve(preset.DetModelPath),
            ClsModelPath = Resolve(preset.ClsModelPath),
            RecModelPath = Resolve(preset.RecModelPath),
            KeysPath = Resolve(preset.KeysPath)
        };
        return InitEngine(models);
    }

    private static RapidOcr CreateKoreanEngine()
    {
        var preset = RapidOcrModelSet.PPOCRv5Latin;
        var models = preset with
        {
            DetModelPath = Resolve(preset.DetModelPath),
            ClsModelPath = Resolve(preset.ClsModelPath),
            RecModelPath = Resolve(KoreanRecModelPath),
            KeysPath = Resolve(KoreanKeysPath)
        };
        return InitEngine(models);
    }

    private static RapidOcr InitEngine(RapidOcrModelSet models)
    {
        var engine = new RapidOcr();
        try
        {
            engine.InitModels(models, numThread: 2);
            return engine;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    private static string Resolve(string path) => Path.Combine(AppContext.BaseDirectory, path);

    public void Dispose()
    {
        if (_cjkLatinEngine.IsValueCreated)
            _cjkLatinEngine.Value.Dispose();
        if (_koreanEngine.IsValueCreated)
            _koreanEngine.Value.Dispose();
    }
}
