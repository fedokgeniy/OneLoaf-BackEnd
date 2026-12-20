namespace OneLoaf.Assistant.Application.Chat;

/// <summary>Counters of the chat: the baker's messages and the switches to the reserve model.</summary>
public interface IAssistantTelemetry
{
    /// <summary>A message of the baker was accepted.</summary>
    /// <param name="language">Detected language.</param>
    /// <param name="suspicious">It looks like an attempt to override the rules.</param>
    void MessageReceived(string language, bool suspicious);

    /// <summary>The reserve model answered instead of the main one.</summary>
    void FallbackUsed();
}
