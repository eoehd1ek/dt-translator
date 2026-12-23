using System.IO;
using RapidOcrNet;
using SkiaSharp;

namespace DeadlyTrickTranslator.Ocr;

internal sealed class RapidOcrEngine : IDisposable
{
    private readonly Lazy<RapidOcr> _engine = new(CreateEngine);

    public string[] ReadLines(SKBitmap image, CancellationToken cancellationToken)
    {
        var options = RapidOcrOptions.PPOCRv6 with { DoAngle = false };
        var result = _engine.Value.Detect(image, options, cancellationToken: cancellationToken);
        return result.TextBlocks.Select(block => block.Text).ToArray();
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
