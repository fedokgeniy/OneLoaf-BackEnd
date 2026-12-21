using System.Globalization;

namespace OneLoaf.Assistant.Application.Chat;

/// <summary>Embedded prompt texts.</summary>
public static class Prompts
{
    /// <summary>System prompt of the chat.</summary>
    public static string System { get; } = Read("Prompts.system.md");

    /// <summary>System prompt of the bake analysis.</summary>
    public static string Analysis { get; } = Read("Prompts.analysis.md");

    /// <summary>System prompt of the answers given during the tour of the app.</summary>
    public static string Tour { get; } = Read("Prompts.tour.md");

    /// <summary>
    /// Said at the start of a conversation when the model did not say it itself: the baker must know that the answers
    /// come from an AI.
    /// </summary>
    public const string AiNotice = "I am the OneLoaf AI assistant.";

    /// <summary><see cref="AiNotice"/> for a conversation in Russian.</summary>
    public const string AiNoticeRussian = "Я ИИ-ассистент OneLoaf.";

    /// <summary>Disclaimer for general advice (no tool was used).</summary>
    public const string AdviceDisclaimer =
        "General information, not based on your data. No guarantee of food safety or allergen content.";

    /// <summary>Correction sent once when the answer has typed numbers without a source or references without a value.</summary>
    public const string NumberCorrection =
        "Your answer has numbers that are not references to a tool result: {0}; references to nothing in the tool results: {1}; and references to values the data does not have: {2}, which you should call unavailable in words. Write the whole answer to the baker again, with every number from the data as a reference such as {{{{t1.total}}}}; call a tool if a value is missing, or say that it is unavailable. Do not mention this request, the references or a correction.";

    /// <summary>Answer when the tool round limit is reached.</summary>
    public const string RoundLimitAnswer =
        "I could not finish this request in a reasonable number of steps. Please rephrase it or use the planning form.";

    /// <summary>Answer when the safety system declined the request.</summary>
    public const string RefusalAnswer = "I can't help with that request.";

    /// <summary>Title of the confirmation message.</summary>
    public const string BatchSavedMessage = "The batch is saved. You can follow it in the production calendar.";

    /// <summary>Confirmation message of a saved recipe.</summary>
    public const string RecipeSavedMessage =
        "The recipe is saved. New ingredients have no price yet: add prices to see what a loaf costs.";

    private static string Read(string name)
    {
        using var stream = typeof(Prompts).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded prompt '{name}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Per-request context: the baker's local date and time zone and, when detected, the language to answer in.</summary>
    public static string Context(DateTimeOffset now, TimeZoneInfo zone, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var context = string.Create(CultureInfo.InvariantCulture,
            $"Today is {local:yyyy-MM-dd dddd}, the time is {local:HH:mm}, the baker's time zone is {zone.Id} (UTC offset {local:zzz}).");
        return language is null ? context : $"{context} The baker's latest message is written in {language}: answer in {language}.";
    }
}
