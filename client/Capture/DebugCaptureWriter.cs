using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace DeadlyTrickTranslator.Capture;

internal sealed class DebugCaptureWriter(string directory, Action<string> log)
{
    private readonly string _path = Path.Combine(directory, "latest-chat.png");
    private bool _logged;

    public void Write(Bitmap crop)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var temporaryPath = _path + ".tmp";
            crop.Save(temporaryPath, ImageFormat.Png);
            File.Move(temporaryPath, _path, overwrite: true);
            if (!_logged)
            {
                log($"Debug capture: {_path}");
                _logged = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            log($"Could not save debug crop: {ex.Message}");
        }
    }
}
