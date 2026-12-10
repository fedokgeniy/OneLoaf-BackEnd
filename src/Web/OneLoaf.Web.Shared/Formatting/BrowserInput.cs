using System.Globalization;

namespace OneLoaf.Web.Shared.Formatting;

/// <summary>
/// Values of the browser's date and time fields. A prefilled field holds minutes only (<c>11:22</c>,
/// <c>2026-12-09T11:22</c>); once the user changes it, the value arrives with seconds (<c>11:22:00</c>). Both are read.
/// </summary>
public static class BrowserInput
{
    private static readonly string[] DateTimeFormats = ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"];

    /// <summary>Reads the value of a <c>datetime-local</c> field as a local date and time.</summary>
    public static bool TryParseLocalDateTime(string? value, out DateTime local) =>
        DateTime.TryParseExact(value, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out local);

    /// <summary>Reads the values of a <c>date</c> and a <c>time</c> field as a local date and time.</summary>
    public static bool TryParseLocalDateTime(string? date, string? time, out DateTime local) =>
        TryParseLocalDateTime($"{date}T{time}", out local);
}
