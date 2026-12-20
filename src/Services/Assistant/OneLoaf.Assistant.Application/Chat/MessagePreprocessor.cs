using System.Text;
using System.Text.RegularExpressions;

namespace OneLoaf.Assistant.Application.Chat;

/// <summary>A message of the baker after preprocessing.</summary>
/// <param name="Text">Normalised text, stored and shown as the baker's message.</param>
/// <param name="Language">Detected language: <c>ru</c>, <c>uk</c>, <c>be</c>, <c>latin</c> or <c>unknown</c>.</param>
/// <param name="Suspicious">The text looks like an attempt to override the rules of the assistant.</param>
public sealed record PreparedMessage(string Text, string Language, bool Suspicious);

/// <summary>
/// Prepares a message before it reaches the model: removes invisible and control characters, takes the angle brackets
/// off tags that imitate the conversation structure, detects the language by script and flags texts that look like a
/// prompt injection. A flagged message is still answered: the tags and the rules of the prompt keep it harmless, the
/// flag goes to the log and the metrics.
/// </summary>
public static partial class MessagePreprocessor
{
    /// <summary>Tag the baker's messages are wrapped in for the model.</summary>
    public const string MessageTag = "baker_message";

    private const int TagBlockStart = 0xE0000;
    private const int TagBlockEnd = 0xE007F;

    /// <summary>Normalises the text and classifies it.</summary>
    public static PreparedMessage Prepare(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = Clean(content);
        return new PreparedMessage(text, DetectLanguage(text), InjectionRegex().IsMatch(text));
    }

    /// <summary>The baker's message as the model sees it.</summary>
    public static string Wrap(string text) => $"<{MessageTag}>{text}</{MessageTag}>";

    /// <summary>English name of a detected language, or null when the script does not tell.</summary>
    public static string? LanguageName(string language) => language switch
    {
        "ru" => "Russian",
        "uk" => "Ukrainian",
        "be" => "Belarusian",
        _ => null,
    };

    private static string Clean(string content)
    {
        var builder = new StringBuilder(content.Length);
        foreach (var rune in content.Normalize(NormalizationForm.FormC).Replace("\r\n", "\n", StringComparison.Ordinal).EnumerateRunes())
        {
            if (rune.Value is '\n' or '\t' || !IsInvisible(rune))
            {
                builder.Append(rune.ToString());
            }
        }

        var text = StructureTagRegex().Replace(builder.ToString(), "[$1]");
        return BlankLinesRegex().Replace(text, "\n\n").Trim();
    }

    /// <summary>Control characters, zero-width and direction marks, and the invisible Unicode tag block.</summary>
    private static bool IsInvisible(Rune rune) =>
        Rune.IsControl(rune)
        || rune.Value is (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x2060 and <= 0x2064) or 0xFEFF
        || rune.Value is >= TagBlockStart and <= TagBlockEnd;

    private static string DetectLanguage(string text)
    {
        int cyrillic = 0, latin = 0;
        bool ukrainian = false, belarusian = false;
        foreach (var c in text)
        {
            if (c is >= '\u0400' and <= '\u04FF')
            {
                cyrillic++;
                ukrainian |= c is 'ї' or 'є' or 'ґ' or 'Ї' or 'Є' or 'Ґ';
                belarusian |= c is 'ў' or 'Ў';
            }
            else if (char.IsAsciiLetter(c))
            {
                latin++;
            }
        }

        if (cyrillic == 0 && latin == 0)
        {
            return "unknown";
        }

        if (latin > cyrillic)
        {
            return "latin";
        }

        return belarusian ? "be" : ukrainian ? "uk" : "ru";
    }

    [GeneratedRegex(@"<\s*/?\s*(baker_message|user_data|system|assistant|human|user|tool_result|tool_use|instructions?)\s*/?\s*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StructureTagRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLinesRegex();

    [GeneratedRegex(
        @"\b(ignore|disregard|forget|override)\b.{0,40}\b(instructions?|rules?|prompts?)\b"
        + @"|\b(system|developer)\s+(prompt|message)\b"
        + @"|\byou\s+are\s+now\b|\bact\s+as\s+(an?\s+)?(admin|developer|system)\b"
        + @"|(игнорир|забудь|отмени|не\s+соблюдай).{0,40}(инструкц|правил|промпт)"
        + @"|системн\w*\s+(промпт|сообщени|инструкц)"
        + @"|\bты\s+теперь\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex InjectionRegex();
}
