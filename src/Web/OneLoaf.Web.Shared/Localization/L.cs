using System.Globalization;

namespace OneLoaf.Web.Shared.Localization;

/// <summary>
/// The texts of the interface in the language the user chose. The language is set once, before the first render
/// (<see cref="LanguageService"/>); changing it reloads the page, so no component has to listen for it.
/// </summary>
public static class L
{
    private static Translations _current = Translations.English;

    /// <summary>The language of the interface.</summary>
    public static Language Language => _current.Language;

    /// <summary>Month and day names for display formats, e.g. <c>date.ToString("ddd d MMM", L.Dates)</c>.</summary>
    public static DateTimeFormatInfo Dates => _current.Dates;

    /// <summary>Switches the texts; called at start only.</summary>
    public static void Use(Translations translations)
    {
        ArgumentNullException.ThrowIfNull(translations);
        _current = translations;
    }

    /// <summary>The text in the current language.</summary>
    public static string T(string text) => _current.Text(text);

    /// <summary>The text in the current language, or null for no text.</summary>
    public static string? Maybe(string? text) => text is null ? null : _current.Text(text);

    /// <summary>The text with its <c>{0}</c> placeholders filled from <paramref name="args"/>.</summary>
    public static string T(string text, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, _current.Text(text), args);

    /// <summary>A text whose English wording has two meanings; <paramref name="context"/> names the one meant.</summary>
    public static string C(string text, string context) => _current.Text(text, context);

    /// <summary>
    /// A counted text with its singular and plural English forms. <c>{0}</c> is the count, <c>{1}</c>… are
    /// <paramref name="args"/>.
    /// </summary>
    public static string N(long count, string one, string other, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, _current.Plural(count, one, other), [count, .. args]);

    /// <summary>A unit code of the API for display: "g" → "г"; unknown codes are shown as they are.</summary>
    public static string Unit(string unit) => _current.Text(unit, "unit");
}
