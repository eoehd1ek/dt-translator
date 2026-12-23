using System.IO;
using DeadlyTrickTranslator.Capture;
using RapidOcrNet;
using SkiaSharp;

namespace DeadlyTrickTranslator.Ocr;

internal sealed class RapidOcrEngine : IDisposable
{
    private readonly Lazy<RapidOcr> _engine = new(CreateEngine);

    public OcrDetectedLine[] ReadLines(SKBitmap image, CancellationToken cancellationToken)
    {
        if (image.Width <= 0 || image.Height <= 0)
            return [];

        var options = RapidOcrOptions.PPOCRv6 with { DoAngle = false };
        var result = _engine.Value.Detect(image, options, cancellationToken: cancellationToken);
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

    private static RapidOcr CreateEngine()
    {
        var preset = RapidOcrModelSet.PPOCRv6Small;
        var models = preset with
        {
            DetModelPath = Resolve(preset.DetModelPath),
            ClsModelPath = Resolve(preset.ClsModelPath),
            RecModelPath = Resolve(preset.RecModelPath),
            KeysPath = Resolve(preset.KeysPath)
        };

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
        if (_engine.IsValueCreated)
            _engine.Value.Dispose();
    }
}
