namespace OneLoaf.Web.Features.Production.Components;

/// <summary>State of a starter on the shelf.</summary>
public enum StarterCondition
{
    /// <summary>No feeding logged yet.</summary>
    NotFed,

    /// <summary>Fed, the peak is ahead.</summary>
    Ripening,

    /// <summary>The peak has come and the next feeding is ahead.</summary>
    AtPeak,

    /// <summary>The time of the next feeding has passed.</summary>
    Overdue,

    /// <summary>Not active.</summary>
    Resting,
}

/// <summary>A line of the back side of a starter card.</summary>
/// <param name="Label">Label.</param>
/// <param name="Value">Formatted value.</param>
public sealed record StarterFact(string Label, string Value);
