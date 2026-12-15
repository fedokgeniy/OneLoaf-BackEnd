namespace OneLoaf.Web.Shared.Localization;

/// <summary>An interface language: its code, its own name and its rule for counted texts.</summary>
public sealed class Language
{
    private readonly Func<long, int> _pluralForm;

    private Language(string code, string name, Func<long, int> pluralForm)
    {
        Code = code;
        Name = name;
        _pluralForm = pluralForm;
    }

    /// <summary>English, the language of the texts in the code.</summary>
    public static Language English { get; } = new("en", "English", count => count == 1 ? 0 : 1);

    /// <summary>Russian: three forms ("1 буханка", "2 буханки", "5 буханок").</summary>
    public static Language Russian { get; } = new("ru", "Русский", RussianForm);

    /// <summary>The languages the interface offers.</summary>
    public static IReadOnlyList<Language> All { get; } = [English, Russian];

    /// <summary>ISO 639-1 code, also the folder of the language files and the <c>lang</c> of the page.</summary>
    public string Code { get; }

    /// <summary>The name of the language in that language.</summary>
    public string Name { get; }

    /// <summary>
    /// The language for a stored or browser language tag ("ru", "ru-RU"); English when it is not offered.
    /// </summary>
    public static Language Find(string? tag)
    {
        var code = tag?.Split('-', '_')[0];
        return All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) ?? English;
    }

    /// <summary>Index of the form of a counted text for <paramref name="count"/>.</summary>
    public int PluralForm(long count) => _pluralForm(Math.Abs(count));

    private static int RussianForm(long count)
    {
        var (tens, ones) = (count % 100, count % 10);
        if (ones == 1 && tens != 11)
        {
            return 0;
        }

        return ones is >= 2 and <= 4 && tens is < 12 or > 14 ? 1 : 2;
    }
}
