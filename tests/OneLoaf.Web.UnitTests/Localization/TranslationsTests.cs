using System.Globalization;
using System.Text.RegularExpressions;

namespace OneLoaf.Web.UnitTests.Localization;

public sealed partial class TranslationsTests
{
    private static readonly Translations Russian = Translations.Load(Language.Russian);

    [Theory]
    [InlineData(1, "1 буханка")]
    [InlineData(3, "3 буханки")]
    [InlineData(5, "5 буханок")]
    [InlineData(11, "11 буханок")]
    [InlineData(21, "21 буханка")]
    [InlineData(112, "112 буханок")]
    public void Plural_RussianCount_UsesTheFormOfTheCount(int count, string expected) =>
        Assert.Equal(expected, string.Format(CultureInfo.InvariantCulture, Russian.Plural(count, "{0} loaf", "{0} loaves"), count));

    [Fact]
    public void Text_NoTranslation_ReturnsTheEnglishText()
    {
        Assert.Equal("Сохранить", Russian.Text("Save"));
        Assert.Equal("No such text", Russian.Text("No such text"));
        Assert.Equal("Save", Translations.English.Text("Save"));
        Assert.Equal("3 loaves", string.Format(CultureInfo.InvariantCulture, Translations.English.Plural(3, "{0} loaf", "{0} loaves"), 3));
    }

    [Fact]
    public void Dates_Russian_NamesMonthsAndDays() =>
        Assert.Equal("пн 23 ноя 2026", new DateOnly(2026, 11, 23).ToString("ddd d MMM yyyy", Russian.Dates));

    [Theory]
    [InlineData("ru-RU", "ru")]
    [InlineData("RU", "ru")]
    [InlineData("de-DE", "en")]
    [InlineData(null, "en")]
    public void Find_BrowserTag_GivesAnOfferedLanguage(string? tag, string expected) =>
        Assert.Equal(expected, Language.Find(tag).Code);

    [Fact]
    public void RussianFiles_EveryText_KeepsPlaceholdersAndAgreesAcrossFiles()
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var file in Translations.FileNames(Language.Russian))
        {
            foreach (var (key, value) in Translations.ReadFile(typeof(Translations).Assembly, file))
            {
                if (all.TryGetValue(key, out var other) && other != value)
                {
                    problems.Add($"'{key}' has two translations");
                }

                all[key] = value;
                if (key.StartsWith('@'))
                {
                    continue;
                }

                if (!Placeholders(key).SetEquals(Placeholders(value)))
                {
                    problems.Add($"'{key}': placeholders differ");
                }

                if (key.Contains('|', StringComparison.Ordinal) && value.Split('|').Length != 3)
                {
                    problems.Add($"'{key}': a counted text needs three forms");
                }
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void RussianFiles_EveryTextOfTheCode_IsTranslated()
    {
        var used = new SortedSet<string>(StringComparer.Ordinal);
        var web = Path.Combine(RepositoryRoot(), "src", "Web");
        var sources = Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        foreach (var source in sources.Select(File.ReadAllText))
        {
            used.UnionWith(PlainText().Matches(source).Select(m => Unescape(m.Groups[1].Value)));
            used.UnionWith(ValidationText().Matches(source).Select(m => Unescape(m.Groups[1].Value)));
            used.UnionWith(CountedText().Matches(source)
                .Select(m => Translations.PluralKey(Unescape(m.Groups[1].Value), Unescape(m.Groups[2].Value))));
            used.UnionWith(ContextText().Matches(source)
                .Select(m => Translations.ContextKey(Unescape(m.Groups[1].Value), Unescape(m.Groups[2].Value))));
            used.UnionWith(UnitText().Matches(source).Select(m => Translations.ContextKey(Unescape(m.Groups[1].Value), "unit")));
        }

        var translated = Russian.Keys.ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(used);
        Assert.Equal([], used.Where(text => !translated.Contains(text)));
    }

    private static HashSet<string> Placeholders(string text) =>
        [.. Placeholder().Matches(text).Select(m => m.Value)];

    private static string Unescape(string literal) => Regex.Unescape(literal);

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OneLoaf.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("""\bL\.(?:T|Maybe)\(\s*"((?:[^"\\]|\\.)*)" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex PlainText();

    [GeneratedRegex("""(?:ErrorMessage\s*=|new\s+ValidationResult\()\s*"((?:[^"\\]|\\.)*)" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ValidationText();

    [GeneratedRegex("""\bL\.N\(\s*[^"]*?,\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex CountedText();

    [GeneratedRegex("""\bL\.C\(\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ContextText();

    [GeneratedRegex("""\bL\.Unit\(\s*"((?:[^"\\]|\\.)*)" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex UnitText();
}
