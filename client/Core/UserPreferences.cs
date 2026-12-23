using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeadlyTrickTranslator.Core;

[JsonConverter(typeof(JsonStringEnumConverter<RoomMode>))]
internal enum RoomMode { Chinese, Japanese }

internal static class RoomLanguages
{
    public static string GetCode(this RoomMode room) => room == RoomMode.Japanese ? "ja" : "zh-CN";
}

internal sealed record UserPreferences(RoomMode Room = RoomMode.Chinese, double OverlayFontSize = 16);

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
            var preferences = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(_path), JsonOptions);
            if (preferences is not null && Enum.IsDefined(preferences.Room) && preferences.OverlayFontSize is >= 11 and <= 30)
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
