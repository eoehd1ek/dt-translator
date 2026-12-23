using System.IO;
using System.Text.Json;
using DeadlyTrickTranslator.Capture;

namespace DeadlyTrickTranslator.Core;

internal sealed class ClientSettings
{
    public required string ServerUrl { get; init; }
    public required string AppToken { get; init; }
    public string OcrSource { get; init; } = "auto";
    public string OcrTarget { get; init; } = "ko";
    public required NormalizedRect NormalizedRect { get; init; }
    public bool EnableConsoleLogging { get; init; }
    public bool LogChatText { get; init; }
    public bool SaveDebugCapture { get; init; }

    public static string LocalDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeadlyTrickTranslator");

    public static ClientSettings Load()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
        var settings = JsonSerializer.Deserialize<ClientSettings>(file)
            ?? throw new InvalidDataException("appsettings.json is empty.");

        if (!settings.NormalizedRect.IsValid)
            throw new InvalidDataException("NormalizedRect must be a positive rectangle within [0, 1].");

        if ((settings.OcrSource != "auto" && !IsLanguage(settings.OcrSource)) || !IsLanguage(settings.OcrTarget))
            throw new InvalidDataException("OcrSource or OcrTarget is not a supported language code.");

        return settings;
    }

    private static bool IsLanguage(string value) => value is "ko" or "zh-CN" or "zh-TW" or "ja" or "en";
}
