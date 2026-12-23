using System.Drawing;

namespace DeadlyTrickTranslator.Capture;

internal readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public bool IsValid => X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1 && Y + Height <= 1;

    public Rectangle ToPixels(Rectangle viewport) => Rectangle.FromLTRB(
        viewport.Left + (int)Math.Floor(X * viewport.Width),
        viewport.Top + (int)Math.Floor(Y * viewport.Height),
        viewport.Left + (int)Math.Ceiling((X + Width) * viewport.Width),
        viewport.Top + (int)Math.Ceiling((Y + Height) * viewport.Height));
}

internal static class ViewportGeometry
{
    public static Rectangle Centered16By9(Rectangle client)
    {
        if (client.Width <= 0 || client.Height <= 0)
            return Rectangle.Empty;

        int width = (int)Math.Min(client.Width, client.Height * 16L / 9);
        int height = (int)Math.Min(client.Height, client.Width * 9L / 16);
        return new Rectangle(client.Left + (client.Width - width) / 2,
            client.Top + (client.Height - height) / 2, width, height);
    }
}
