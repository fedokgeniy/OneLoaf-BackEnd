using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OneLoaf.Assistant.Application.Verification;

/// <summary>Answer with its references replaced by values.</summary>
/// <param name="Text">The answer; a reference without a value is shown as <c>[?]</c>.</param>
/// <param name="Broken">References that name nothing in the tool results.</param>
/// <param name="Empty">References to a value the data does not have (null), shown as <c>—</c>.</param>
/// <param name="Bound">Number of references replaced by a value.</param>
public sealed record BindingResult(string Text, IReadOnlyList<string> Broken, IReadOnlyList<string> Empty, int Bound);

/// <summary>
/// Late binding of numbers (US-35): every tool result is shown to the model as a flat list of references such as
/// <c>t2.total</c>, the model writes <c>{{t2.total}}</c> instead of the number, and the server inserts the exact value
/// of the tool result. The model chooses which value to show; it never types the value itself.
/// </summary>
public static partial class NumberBinder
{
    /// <summary>What the baker sees in place of a reference to nothing.</summary>
    public const string Unknown = "[?]";

    /// <summary>What the baker sees in place of a value the data does not have (null).</summary>
    public const string NoValue = "—";

    private static readonly JsonSerializerOptions FlatJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Adds the values of a tool result to <paramref name="references"/> under <paramref name="prefix"/> and returns the
    /// flat list the model reads; a result that is not JSON is returned unchanged.
    /// </summary>
    public static string Flatten(string json, string prefix, IDictionary<string, JsonElement> references)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(references);
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return json;
        }

        var flat = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        Walk(root, prefix, flat);
        foreach (var (key, value) in flat)
        {
            references[key] = value;
        }

        return JsonSerializer.Serialize(flat, FlatJson);
    }

    /// <summary>Replaces every reference of <paramref name="text"/> with its value formatted for <paramref name="culture"/>.</summary>
    public static BindingResult Bind(string text, IReadOnlyDictionary<string, JsonElement> references, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(culture);
        var broken = new List<string>();
        var empty = new List<string>();
        var count = 0;
        var bound = ReferenceRegex().Replace(text, match =>
        {
            var key = match.Groups["key"].Value;
            var filter = match.Groups["filter"].Value;
            if (references.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Null)
            {
                empty.Add(key);
                return NoValue;
            }

            if (references.TryGetValue(key, out value) && Format(value, filter, culture) is { } formatted)
            {
                count++;
                return formatted;
            }

            broken.Add(filter.Length == 0 ? key : $"{key}|{filter}");
            return Unknown;
        });
        return new BindingResult(bound, broken.Distinct(StringComparer.Ordinal).ToList(), empty.Distinct(StringComparer.Ordinal).ToList(), count);
    }

    /// <summary>The text without its references: the numbers the model typed itself.</summary>
    public static string WithoutReferences(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ReferenceRegex().Replace(text, string.Empty);
    }

    /// <summary>Culture of the baker's language, used for decimal separators and month names.</summary>
    public static CultureInfo CultureFor(string language) => CultureInfo.GetCultureInfo(language switch
    {
        "ru" => "ru-RU",
        "uk" => "uk-UA",
        "be" => "be-BY",
        _ => "en-GB",
    });

    private static void Walk(JsonElement element, string path, Dictionary<string, JsonElement> flat)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Walk(property.Value, $"{path}.{property.Name}", flat);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, $"{path}.{index++}", flat);
                }

                break;
            default:
                flat[path] = element;
                break;
        }
    }

    private static string? Format(JsonElement value, string filter, CultureInfo culture) => value.ValueKind switch
    {
        JsonValueKind.Number when filter.Length == 0 => FormatNumber(value.GetRawText(), culture),
        JsonValueKind.String => FormatString(value.GetString() ?? string.Empty, filter, culture),
        JsonValueKind.True or JsonValueKind.False when filter.Length == 0 => value.GetRawText(),
        _ => null,
    };

    /// <summary>
    /// The number as the Core API wrote it: two decimals stay (money), other trailing zeros go (quantities stored
    /// with three decimals).
    /// </summary>
    private static string FormatNumber(string raw, CultureInfo culture)
    {
        var number = decimal.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        var point = raw.IndexOf('.', StringComparison.Ordinal);
        var decimals = point < 0 || raw.Contains('e', StringComparison.OrdinalIgnoreCase) ? 0 : raw.Length - point - 1;
        var format = decimals == 2 && number != decimal.Truncate(number) ? "0.00" : "0.############";
        return number.ToString(format, culture);
    }

    private static string? FormatString(string value, string filter, CultureInfo culture)
    {
        if (value.Length >= 20 && value[10] == 'T'
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
        {
            return filter switch
            {
                "" => instant.ToString("d MMMM, HH:mm", culture),
                "time" => instant.ToString("HH:mm", culture),
                "date" => instant.ToString("d MMMM", culture),
                _ => null,
            };
        }

        if (value.Length == 10 && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return filter is "" or "date" ? date.ToString("d MMMM yyyy", culture) : null;
        }

        return filter.Length == 0 ? value : null;
    }

    // One brace on either side is accepted as well, so that a slip of the model never reaches the baker as raw text.
    [GeneratedRegex(@"\{\{?\s*(?<key>t\d+(?:\.[\w\-]+)+)\s*(?:\|\s*(?<filter>\w+)\s*)?\}?\}")]
    private static partial Regex ReferenceRegex();
}
