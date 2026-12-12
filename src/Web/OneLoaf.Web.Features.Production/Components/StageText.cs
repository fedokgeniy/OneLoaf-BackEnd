using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Formatting;

namespace OneLoaf.Web.Features.Production.Components;

/// <summary>Texts of a batch stage shared by the current stage card and the plan.</summary>
public static class StageText
{
    /// <summary>Name of the stage with its load, e.g. "Baking · load 1 of 2".</summary>
    public static string Name(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return stage is { LoadNo: { } load, LoadCount: > 1 } ? $"{stage.Name} · load {load} of {stage.LoadCount}" : stage.Name;
    }

    /// <summary>The oven or mixer with what it holds, e.g. "Oven 2 · 4 loaves"; null for a stage without equipment.</summary>
    public static string? Load(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return stage switch
        {
            { Loaves: { } loaves } => stage.EquipmentName is null ? DisplayFormat.Loaves(loaves) : $"{stage.EquipmentName} · {DisplayFormat.Loaves(loaves)}",
            { DoughWeightG: { } dough } => stage.EquipmentName is null ? $"{DisplayFormat.Grams(dough)} of dough" : $"{stage.EquipmentName} · {DisplayFormat.Grams(dough)} of dough",
            _ => null,
        };
    }

    /// <summary>The oven or mixer alone, e.g. "Oven 2".</summary>
    public static string? Equipment(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return stage.EquipmentName ?? (stage.Loaves is not null ? "Oven" : stage.DoughWeightG is not null ? "Mixer" : null);
    }

    /// <summary>Planned start and latest end with the duration.</summary>
    public static string Planned(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return $"{DisplayFormat.Time(stage.PlannedStartAt)}–{DisplayFormat.Time(stage.PlannedEndMaxAt)}";
    }

    /// <summary>Temperature of the stage in the recipe.</summary>
    public static string? Temperature(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return stage.TemperatureC is { } c ? $"{DisplayFormat.Number(c, 0)} °C" : null;
    }

    /// <summary>Status word.</summary>
    public static string Status(string status) => status switch
    {
        StageStatuses.Running => "Running",
        StageStatuses.Done => "Done",
        StageStatuses.Skipped => "Skipped",
        _ => "Planned",
    };

    /// <summary>Badge class of the status.</summary>
    public static string Badge(string status) => status switch
    {
        StageStatuses.Running => "ol-badge--running",
        StageStatuses.Done => "ol-badge--done",
        StageStatuses.Skipped => "ol-badge--neutral",
        _ => "ol-badge--planned",
    };
}
