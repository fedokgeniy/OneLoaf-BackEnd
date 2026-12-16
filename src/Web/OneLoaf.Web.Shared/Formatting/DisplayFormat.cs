using System.Globalization;

namespace OneLoaf.Web.Shared.Formatting;

/// <summary>
/// Display formatting only — every value comes from the API; nothing here computes a business number (rule 1).
/// Thousands use a narrow no-break space ("1 500 g"), decimals a point, as in the mockups; words and unit codes are
/// shown in the interface language.
/// </summary>
public static class DisplayFormat
{
    private const char ThousandsSeparator = ' ';

    private static readonly NumberFormatInfo Numbers = new()
    {
        NumberDecimalSeparator = ".",
        NumberGroupSeparator = ThousandsSeparator.ToString(),
        NumberGroupSizes = [3],
    };

    /// <summary>"1 loaf", "3 loaves".</summary>
    public static string Loaves(int count) =>
        L.N(count, "{0} loaf", "{0} loaves");

    /// <summary>Date in the user's language and time zone, e.g. "23 Nov 2026".</summary>
    public static string Date(DateTimeOffset value) =>
        value.ToLocalTime().ToString("d MMM yyyy", L.Dates);

    /// <summary>Date without the year, e.g. "23 Nov".</summary>
    public static string ShortDate(DateTimeOffset value) =>
        value.ToLocalTime().ToString("d MMM", L.Dates);

    /// <summary>Day of the week and date, e.g. "Sun 13 Dec".</summary>
    public static string Day(DateTimeOffset value) =>
        value.ToLocalTime().ToString("ddd d MMM", L.Dates);

    /// <summary>Day and clock time, e.g. "Sun 13 Dec, 20:00".</summary>
    public static string DayTime(DateTimeOffset value) => $"{Day(value)}, {Time(value)}";

    /// <summary>Time window with its day of the week, e.g. "Mon 08:40–11:50"; both days are named when it crosses midnight.</summary>
    public static string DayWindow(DateTimeOffset from, DateTimeOffset to)
    {
        var (start, end) = (from.ToLocalTime(), to.ToLocalTime());
        var day = start.ToString("ddd", L.Dates);
        return start.Date == end.Date
            ? $"{day} {Time(from)}–{Time(to)}"
            : $"{day} {Time(from)}–{end.ToString("ddd", L.Dates)} {Time(to)}";
    }

    /// <summary>Date, e.g. "23 Nov 2026".</summary>
    public static string Date(DateOnly value) => value.ToString("d MMM yyyy", L.Dates);

    /// <summary>Percent without trailing zeros, e.g. "12 %", "12.8 %".</summary>
    public static string Percent(decimal value) => Number(value, 2) + " %";

    /// <summary>Number with up to <paramref name="decimals"/> decimals and grouped thousands, e.g. "1 500", "1.875".</summary>
    public static string Number(decimal value, int decimals = 3) =>
        value.ToString("#,0." + new string('#', decimals), Numbers);

    /// <summary>Quantity with its unit code, e.g. "1 500 g", "1.875 kWh", "3 pcs".</summary>
    public static string Quantity(decimal value, string? unit) =>
        string.IsNullOrEmpty(unit) ? Number(value) : $"{Number(value)} {L.Unit(unit)}";

    /// <summary>Weight in grams, e.g. "2 880 g".</summary>
    public static string Grams(decimal grams) => Number(grams, 0) + " " + L.Unit("g");

    /// <summary>Money amount with exactly two decimals, e.g. "6.05", or "6.05 EUR" with a currency.</summary>
    public static string Money(decimal amount, string? currency = null) =>
        amount.ToString("#,0.00", Numbers) + (string.IsNullOrEmpty(currency) ? string.Empty : " " + currency);

    /// <summary>
    /// Unit price as the API sends it per base unit; grams and millilitres are shown per kilogram / litre, which is a
    /// change of display unit only ("0.00135 /g" → "1.35 /kg", or "1.35 EUR/kg" with a currency).
    /// </summary>
    public static string UnitPrice(decimal price, string? unit, string? currency = null)
    {
        var per = string.IsNullOrEmpty(currency) ? " /" : " " + currency + "/";
        return unit switch
        {
            "g" => Money(price * 1000m) + per + L.Unit("kg"),
            "ml" => Money(price * 1000m) + per + L.Unit("l"),
            null or "" => Number(price, 4),
            _ => Money(price) + per + L.Unit(unit),
        };
    }

    /// <summary>Time left on a countdown: "1:24:05", "24:05", "0:07"; never negative.</summary>
    public static string Countdown(TimeSpan left)
    {
        var seconds = Math.Max(0L, (long)Math.Ceiling(left.TotalSeconds));
        var (hours, minutes, rest) = (seconds / 3600, seconds / 60 % 60, seconds % 60);
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{rest:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{rest:00}");
    }

    /// <summary>Duration in minutes: "45 min", "1 h 30 min", "4 h".</summary>
    public static string Duration(int minutes)
    {
        if (minutes < 60)
        {
            return L.T("{0} min", minutes);
        }

        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest == 0 ? L.T("{0} h", hours) : L.T("{0} h {1} min", hours, rest);
    }

    /// <summary>Duration range: "15–20 min", "4–5 h", "45 min–1 h 30 min"; one value when min equals max.</summary>
    public static string DurationRange(int minMinutes, int maxMinutes)
    {
        if (minMinutes == maxMinutes)
        {
            return Duration(minMinutes);
        }

        if (maxMinutes < 60)
        {
            return L.T("{0}–{1} min", minMinutes, maxMinutes);
        }

        if (minMinutes % 60 == 0 && maxMinutes % 60 == 0)
        {
            return L.T("{0}–{1} h", minMinutes / 60, maxMinutes / 60);
        }

        return $"{Duration(minMinutes)}–{Duration(maxMinutes)}";
    }

    /// <summary>Local clock time, e.g. "08:15".</summary>
    public static string Time(DateTimeOffset value) =>
        value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Time window, e.g. "23:05–02:20 next day" relative to <paramref name="reference"/>; the day is named when it is not
    /// the reference day.
    /// </summary>
    public static string TimeWindow(DateTimeOffset from, DateTimeOffset to, DateTimeOffset reference)
    {
        var text = $"{Time(from)}–{Time(to)}";
        var days = to.ToLocalTime().Date - reference.ToLocalTime().Date;
        return days.Days switch
        {
            0 => text,
            1 => L.T("{0} next day", text),
            _ => $"{text} ({Date(to)})",
        };
    }
}
