using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace OneLoaf.Web.Shared.Localization;

/// <summary>
/// The texts of one interface language. The English text is the key, so English needs no file and a missing
/// translation is shown in English (ADR-F13). The files are the embedded <c>Localization/Languages/{code}/*.json</c>.
/// </summary>
public sealed class Translations
{
    private const string ResourceRoot = "OneLoaf.Web.Shared.Localization.Languages.";
    private const char FormSeparator = '|';

    private readonly FrozenDictionary<string, string> _texts;

    private Translations(Language language, FrozenDictionary<string, string> texts)
    {
        Language = language;
        _texts = texts;
        Dates = BuildDates();
    }

    /// <summary>English: every text is returned as written in the code.</summary>
    public static Translations English { get; } = new(Language.English, FrozenDictionary<string, string>.Empty);

    /// <summary>The language of these texts.</summary>
    public Language Language { get; }

    /// <summary>Month and day names of the language for display formats such as <c>"ddd d MMM"</c>.</summary>
    public DateTimeFormatInfo Dates { get; }

    /// <summary>Number of translated texts.</summary>
    public int Count => _texts.Count;

    /// <summary>The English texts that have a translation.</summary>
    public IEnumerable<string> Keys => _texts.Keys;

    /// <summary>Reads the embedded files of the language; English has none.</summary>
    public static Translations Load(Language language)
    {
        ArgumentNullException.ThrowIfNull(language);
        if (language == Language.English)
        {
            return English;
        }

        var assembly = typeof(Translations).Assembly;
        var prefix = ResourceRoot + language.Code + ".";
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
        {
            foreach (var (key, value) in ReadFile(assembly, name))
            {
                texts[key] = value;
            }
        }

        return new Translations(language, texts.ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>The texts of one embedded file, as written.</summary>
    public static IReadOnlyDictionary<string, string> ReadFile(Assembly assembly, string resourceName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Language file '{resourceName}' is not embedded.");
        return JsonSerializer.Deserialize(stream, TranslationsJsonContext.Default.DictionaryStringString) ?? [];
    }

    /// <summary>Names of the embedded files of a language.</summary>
    public static IEnumerable<string> FileNames(Language language)
    {
        ArgumentNullException.ThrowIfNull(language);
        var prefix = ResourceRoot + language.Code + ".";
        return typeof(Translations).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>The translation of an English text, or the text itself.</summary>
    public string Text(string text) => _texts.GetValueOrDefault(text, text);

    /// <summary>The translation of an English text that has a second meaning, told apart by <paramref name="context"/>.</summary>
    public string Text(string text, string context) => _texts.GetValueOrDefault(ContextKey(text, context), text);

    /// <summary>The form of a counted text for <paramref name="count"/>, e.g. "{0} loaf" / "{0} loaves".</summary>
    public string Plural(long count, string one, string other)
    {
        if (!_texts.TryGetValue(PluralKey(one, other), out var forms))
        {
            return count == 1 ? one : other;
        }

        var parts = forms.Split(FormSeparator);
        return parts[Math.Min(Language.PluralForm(count), parts.Length - 1)];
    }

    /// <summary>Key of a counted text in a language file.</summary>
    public static string PluralKey(string one, string other) => one + FormSeparator + other;

    /// <summary>Key of a text with a context in a language file.</summary>
    public static string ContextKey(string text, string context) => $"{text} // {context}";

    private DateTimeFormatInfo BuildDates()
    {
        var dates = (DateTimeFormatInfo)CultureInfo.InvariantCulture.DateTimeFormat.Clone();
        if (Names("@months.short", 12) is { } shortMonths)
        {
            dates.AbbreviatedMonthNames = [.. shortMonths, string.Empty];
            dates.AbbreviatedMonthGenitiveNames = [.. Names("@months.short.genitive", 12) ?? shortMonths, string.Empty];
        }

        if (Names("@months", 12) is { } months)
        {
            dates.MonthNames = [.. months, string.Empty];
            dates.MonthGenitiveNames = [.. Names("@months.genitive", 12) ?? months, string.Empty];
        }

        if (Names("@days.short", 7) is { } shortDays)
        {
            dates.AbbreviatedDayNames = shortDays;
        }

        if (Names("@days", 7) is { } days)
        {
            dates.DayNames = days;
        }

        return DateTimeFormatInfo.ReadOnly(dates);
    }

    private string[]? Names(string key, int count) =>
        _texts.TryGetValue(key, out var value) && value.Split(FormSeparator) is { } names && names.Length == count
            ? names
            : null;
}
