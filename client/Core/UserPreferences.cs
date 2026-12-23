using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeadlyTrickTranslator.Core;

[JsonConverter(typeof(JsonStringEnumConverter<TranslationLanguage>))]
internal enum TranslationLanguage
{
    ChineseSimplified,
    ChineseTraditional,
    English,
    Japanese,
    Korean
}

internal static class TranslationLanguages
{
    // Strictly A-Z alphabetical order in English for neutral ordering.
    public static readonly IReadOnlyList<TranslationLanguage> All =
    [
        TranslationLanguage.ChineseSimplified,
        TranslationLanguage.ChineseTraditional,
        TranslationLanguage.English,
        TranslationLanguage.Japanese,
        TranslationLanguage.Korean
    ];

    public static string GetCode(this TranslationLanguage language) => language switch
    {
        TranslationLanguage.ChineseSimplified => "zh-CN",
        TranslationLanguage.ChineseTraditional => "zh-TW",
        TranslationLanguage.English => "en",
        TranslationLanguage.Japanese => "ja",
        TranslationLanguage.Korean => "ko",
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, null)
    };

    public static string GetBadgeCode(this TranslationLanguage language) => language switch
    {
        TranslationLanguage.ChineseSimplified => "ZH-CN",
        TranslationLanguage.ChineseTraditional => "ZH-TW",
        TranslationLanguage.English => "EN",
        TranslationLanguage.Japanese => "JA",
        TranslationLanguage.Korean => "KO",
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, null)
    };

    public static string GetDisplayName(this TranslationLanguage language) => language switch
    {
        TranslationLanguage.ChineseSimplified => "Chinese (Simplified)",
        TranslationLanguage.ChineseTraditional => "Chinese (Traditional)",
        TranslationLanguage.English => "English",
        TranslationLanguage.Japanese => "Japanese",
        TranslationLanguage.Korean => "Korean",
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, null)
    };
}

internal sealed record UserPreferences(
    TranslationLanguage Source = TranslationLanguage.ChineseSimplified,
    TranslationLanguage Target = TranslationLanguage.Korean,
    double OverlayFontSize = 16);

internal sealed class UserPreferencesStore(Action<string> log)
{
    private readonly string _path = Path.Combine(ClientSettings.LocalDataDirectory, "config.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public UserPreferences Load()
    {
        try
        {
            if (!File.Exists(_path))
                return new();

            var raw = File.ReadAllText(_path);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            // Migrate legacy config.json that used { "Room": "Chinese" | "Japanese" }.
            if (root.ValueKind == JsonValueKind.Object
                && !root.TryGetProperty("Source", out _)
                && root.TryGetProperty("Room", out var legacyRoom))
            {
                var source = string.Equals(legacyRoom.GetString(), "Japanese", StringComparison.OrdinalIgnoreCase)
                    ? TranslationLanguage.Japanese
                    : TranslationLanguage.ChineseSimplified;
                double fontSize = root.TryGetProperty("OverlayFontSize", out var fontProp)
                    && fontProp.TryGetDouble(out var parsedFont) && parsedFont is >= 11 and <= 30
                    ? parsedFont : 16;
                return new UserPreferences(source, TranslationLanguage.Korean, fontSize);
            }

            var preferences = JsonSerializer.Deserialize<UserPreferences>(raw, JsonOptions);
            if (preferences is not null
                && Enum.IsDefined(preferences.Source)
                && Enum.IsDefined(preferences.Target)
                && preferences.Source != preferences.Target
                && preferences.OverlayFontSize is >= 11 and <= 30)
                return preferences;

            log("Invalid user preferences; using defaults.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"Could not read user preferences: {ex.Message}");
        }
        return new();
    }

    public bool Save(UserPreferences preferences)
    {
        try
        {
            Directory.CreateDirectory(ClientSettings.LocalDataDirectory);
            var temporaryPath = _path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences, JsonOptions));
            File.Move(temporaryPath, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Could not save user preferences: {ex.Message}");
            return false;
        }
    }
}
