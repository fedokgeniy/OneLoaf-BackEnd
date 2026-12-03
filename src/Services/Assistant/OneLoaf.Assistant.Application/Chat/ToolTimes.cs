using System.Globalization;
using System.Text.RegularExpressions;

namespace OneLoaf.Assistant.Application.Chat;

/// <summary>
/// The Core API answers in UTC. Before a tool result goes to the model its timestamps are rewritten in the baker's time
/// zone, so the model reads the clock times it has to show and never converts them itself.
/// </summary>
public static partial class ToolTimes
{
    private const string EscapedPlus = "\\u002B";

    /// <summary>The JSON with every ISO 8601 timestamp (with Z or an offset) shown in <paramref name="zone"/>.</summary>
    public static string ToLocal(string json, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(zone);
        return TimestampRegex().Replace(json, match =>
            DateTimeOffset.TryParse(match.Groups[2].Value.Replace(EscapedPlus, "+", StringComparison.OrdinalIgnoreCase),
                CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var instant)
                ? match.Groups[1].Value
                  + TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)
                  + match.Groups[3].Value
                : match.Value);
    }

    // The quotes may be escaped (a plan carried as a JSON string inside the result), and the serializer writes the plus
    // of an offset as +.
    [GeneratedRegex(@"(\\?"")(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|(?:[+-]|\\u002B)\d{2}:\d{2}))(\\?"")", RegexOptions.IgnoreCase)]
    private static partial Regex TimestampRegex();
}
