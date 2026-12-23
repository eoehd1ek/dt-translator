using System.Text;

namespace DeadlyTrickTranslator.Translation;

internal readonly record struct TranslationKey(string TargetLanguage, string NormalizedText);

internal static class TextNormalizer
{
    public static string Normalize(string text)
    {
        var normalized = text.Trim().Normalize(NormalizationForm.FormKC);
        var key = new StringBuilder(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) || rune.Value is >= '0' and <= '9' or '?' or '!' or '~' or '/')
                key.Append(rune.ToString());
        }
        return key.ToString();
    }
}
