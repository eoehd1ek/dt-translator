using System.Text;
using System.Text.RegularExpressions;

namespace DeadlyTrickTranslator.Translation;

internal readonly record struct TranslationKey(string TargetLanguage, string NormalizedText);

internal static class TextNormalizer
{
    public static string Normalize(string text)
    {
        var normalized = text.Trim().Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var key = new StringBuilder(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) || rune.Value is >= '0' and <= '9' or '?' or '!' or '~' or '/')
                key.Append(rune.ToString());
        }
        return key.ToString();
    }
}

internal static partial class TranslationFilter
{
    private static readonly string[] KoreanOcrCorrectionTokens = ["연구실", "리안"];

    [GeneratedRegex("^/[A-Za-z0-9_-]+$")]
    private static partial Regex SlashCommandRegex();

    public static bool NeedsTranslation(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || SlashCommandRegex().IsMatch(trimmed))
            return false;

        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (Rune.IsLetter(rune))
                return true;
        }
        return false;
    }

    public static bool IsAlreadyInTargetLanguage(string text, string targetLanguage)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return false;

        if (string.Equals(targetLanguage, "ko", StringComparison.OrdinalIgnoreCase))
        {
            bool hasHangul = false;
            foreach (var rune in trimmed.EnumerateRunes())
            {
                if (!Rune.IsLetter(rune))
                    continue;
                if (!IsHangul(rune.Value))
                    return false;
                hasHangul = true;
            }
            if (!hasHangul)
                return false;
            foreach (var token in KoreanOcrCorrectionTokens)
            {
                if (trimmed.Contains(token, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        if (string.Equals(targetLanguage, "ja", StringComparison.OrdinalIgnoreCase))
        {
            bool hasKana = false;
            foreach (var rune in trimmed.EnumerateRunes())
            {
                if (!Rune.IsLetter(rune))
                    continue;
                if (IsKana(rune.Value))
                    hasKana = true;
                else if (!IsHan(rune.Value) && rune.Value is not (0x3005 or 0x30FC or 0xFF70))
                    return false;
            }
            return hasKana;
        }

        return false;
    }

    public static bool ShouldBypass(string text, string targetLanguage) =>
        !NeedsTranslation(text) || IsAlreadyInTargetLanguage(text, targetLanguage);

    private static bool IsHangul(int cp) => cp is
        (>= 0xAC00 and <= 0xD7AF)
        or (>= 0x1100 and <= 0x11FF)
        or (>= 0x3130 and <= 0x318F)
        or (>= 0xA960 and <= 0xA97F)
        or (>= 0xD7B0 and <= 0xD7FF);

    private static bool IsKana(int cp) => cp is
        (>= 0x3040 and <= 0x309F)
        or (>= 0x30A0 and <= 0x30FF)
        or (>= 0x31F0 and <= 0x31FF)
        or (>= 0xFF65 and <= 0xFF9F);

    private static bool IsHan(int cp) => cp is
        (>= 0x3400 and <= 0x4DBF)
        or (>= 0x4E00 and <= 0x9FFF)
        or (>= 0xF900 and <= 0xFAFF)
        or (>= 0x20000 and <= 0x2FA1F);
}
