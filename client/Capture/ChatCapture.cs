using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace DeadlyTrickTranslator.Capture;

internal sealed class ChatCapture(GameWindowTracker tracker, NormalizedRect normalizedRect, DebugCaptureWriter? debugWriter)
{
    internal static readonly NormalizedRect MessagePanelRect = new(0.365, 0.245, 0.265, 0.525);
    private static readonly NormalizedRect MessageInputProbeRect = new(0.340, 0.770, 0.275, 0.055);
    private const int OcrWidth = 550;
    private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;

    public SKBitmap? Capture(GameWindow window, Rectangle client, out Rectangle region)
    {
        region = normalizedRect.ToPixels(ViewportGeometry.Centered16By9(client));
        return CaptureRegion(window, client, region, writeDebug: true);
    }

    public SKBitmap? CaptureMessagePanel(GameWindow window, Rectangle client, out Rectangle region)
    {
        var viewport = ViewportGeometry.Centered16By9(client);
        var probeRegion = MessageInputProbeRect.ToPixels(viewport);
        region = MessagePanelRect.ToPixels(viewport);
        if (probeRegion.Width < 20 || probeRegion.Height < 10 || !IsInsideDesktop(probeRegion))
            return null;

        using var probe = CopyScreenRegion(window, client, probeRegion);
        if (probe is null || !HasMessageInputBoxBorder(probe))
            return null;

        return CaptureRegion(window, client, region, writeDebug: false);
    }

    internal static bool HasMessageInputBoxBorder(Bitmap probe)
    {
        int width = probe.Width;
        int height = probe.Height;
        if (width < 20 || height < 10)
            return false;

        var pixels = probe.LockBits(new Rectangle(Point.Empty, probe.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            int stride = pixels.Stride;
            var buffer = new byte[stride * height];
            Marshal.Copy(pixels.Scan0, buffer, 0, buffer.Length);

            int xStart = (int)(width * 0.05);
            int xEnd = (int)(width * 0.95);
            int yStart = (int)(height * 0.20);
            int yEnd = (int)(height * 0.80);

            double topWhite = MaxHorizontalWhiteRatio(buffer, stride, xStart, xEnd, (int)(height * 0.05), (int)(height * 0.25));
            double bottomWhite = MaxHorizontalWhiteRatio(buffer, stride, xStart, xEnd, (int)(height * 0.72), (int)(height * 0.95));
            double leftWhite = MaxVerticalWhiteRatio(buffer, stride, yStart, yEnd, 0, Math.Max(1, (int)(width * 0.06)));
            double rightWhite = MaxVerticalWhiteRatio(buffer, stride, yStart, yEnd, Math.Min(width - 1, (int)(width * 0.94)), width);
            if (topWhite < 0.85 || bottomWhite < 0.85 || leftWhite < 0.70 || rightWhite < 0.70)
                return false;

            int midX0 = (int)(width * 0.45);
            int midX1 = (int)(width * 0.90);
            int midY0 = (int)(height * 0.30);
            int midY1 = (int)(height * 0.70);
            int darkCount = 0;
            int total = 0;
            for (int y = midY0; y < midY1; y++)
            {
                int row = y * stride;
                for (int x = midX0; x < midX1; x++)
                {
                    int offset = row + x * 4;
                    if (buffer[offset] + buffer[offset + 1] + buffer[offset + 2] < 180 * 3)
                        darkCount++;
                    total++;
                }
            }

            return total > 0 && (double)darkCount / total >= 0.65;
        }
        finally
        {
            probe.UnlockBits(pixels);
        }
    }

    private SKBitmap? CaptureRegion(GameWindow window, Rectangle client, Rectangle region, bool writeDebug)
    {
        if (region.Width <= 0 || region.Height <= 0 || !IsInsideDesktop(region))
            return null;

        using var crop = CopyScreenRegion(window, client, region);
        if (crop is null)
            return null;

        if (writeDebug)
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

    private Bitmap? CopyScreenRegion(GameWindow window, Rectangle client, Rectangle region)
    {
        var crop = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppRgb);
        try
        {
            using (var graphics = Graphics.FromImage(crop))
            {
                if (tracker.GetVisibleClientBounds(window) != client)
                {
                    crop.Dispose();
                    return null;
                }
                graphics.CopyFromScreen(region.Location, Point.Empty, region.Size);
            }

            if (tracker.GetVisibleClientBounds(window) != client)
            {
                crop.Dispose();
                return null;
            }
            return crop;
        }
        catch
        {
            crop.Dispose();
            throw;
        }
    }

    private static bool IsInsideDesktop(Rectangle region)
    {
        var desktop = new Rectangle(NativeWindow.GetSystemMetrics(SmXVirtualScreen), NativeWindow.GetSystemMetrics(SmYVirtualScreen),
            NativeWindow.GetSystemMetrics(SmCxVirtualScreen), NativeWindow.GetSystemMetrics(SmCyVirtualScreen));
        return desktop.Contains(region);
    }

    private static double MaxHorizontalWhiteRatio(byte[] buffer, int stride, int xStart, int xEnd, int yStart, int yEnd)
    {
        int count = xEnd - xStart;
        if (count <= 0)
            return 0;
        double best = 0;
        for (int y = yStart; y < yEnd; y++)
        {
            int row = y * stride;
            int white = 0;
            for (int x = xStart; x < xEnd; x++)
            {
                int offset = row + x * 4;
                if (buffer[offset] > 225 && buffer[offset + 1] > 225 && buffer[offset + 2] > 225)
                    white++;
            }
            double ratio = (double)white / count;
            if (ratio > best)
                best = ratio;
        }
        return best;
    }

    private static double MaxVerticalWhiteRatio(byte[] buffer, int stride, int yStart, int yEnd, int xStart, int xEnd)
    {
        int count = yEnd - yStart;
        if (count <= 0)
            return 0;
        double best = 0;
        for (int x = xStart; x < xEnd; x++)
        {
            int white = 0;
            for (int y = yStart; y < yEnd; y++)
            {
                int offset = y * stride + x * 4;
                if (buffer[offset] > 225 && buffer[offset + 1] > 225 && buffer[offset + 2] > 225)
                    white++;
            }
            double ratio = (double)white / count;
            if (ratio > best)
                best = ratio;
        }
        return best;
    }
}
