using System.Drawing;
using System.Drawing.Imaging;
using SkiaSharp;

namespace DeadlyTrickTranslator.Capture;

internal sealed class ChatCapture(GameWindowTracker tracker, NormalizedRect normalizedRect, DebugCaptureWriter? debugWriter)
{
    private const int OcrWidth = 550;
    private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;

    public SKBitmap? Capture(GameWindow window, Rectangle client, out Rectangle region)
    {
        region = normalizedRect.ToPixels(ViewportGeometry.Centered16By9(client));
        var desktop = new Rectangle(NativeWindow.GetSystemMetrics(SmXVirtualScreen), NativeWindow.GetSystemMetrics(SmYVirtualScreen),
            NativeWindow.GetSystemMetrics(SmCxVirtualScreen), NativeWindow.GetSystemMetrics(SmCyVirtualScreen));
        if (region.Width <= 0 || region.Height <= 0 || !desktop.Contains(region))
            return null;

        using var crop = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(crop))
        {
            if (tracker.GetVisibleClientBounds(window) != client)
                return null;
            graphics.CopyFromScreen(region.Location, Point.Empty, region.Size);
        }

        if (tracker.GetVisibleClientBounds(window) != client)
            return null;

        debugWriter?.Write(crop);
        var pixels = crop.LockBits(new Rectangle(Point.Empty, crop.Size), ImageLockMode.ReadOnly, crop.PixelFormat);
        try
        {
            using var view = new SKBitmap();
            var source = new SKImageInfo(crop.Width, crop.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            if (!view.InstallPixels(source, pixels.Scan0, pixels.Stride))
                throw new InvalidOperationException("Could not read the captured pixels.");

            int height = Math.Max(1, (int)Math.Round(OcrWidth * (double)crop.Height / crop.Width));
            return view.Resize(source.WithSize(OcrWidth, height), new SKSamplingOptions(SKFilterMode.Linear))
                ?? throw new InvalidOperationException("Could not resize the chat crop.");
        }
        finally
        {
            crop.UnlockBits(pixels);
        }
    }
}
