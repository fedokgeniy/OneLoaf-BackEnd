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
        return stage is { LoadNo: { } load, LoadCount: > 1 } ? $"{stage.Name} · {L.T("load {0} of {1}", load, stage.LoadCount)}" : stage.Name;
    }

    /// <summary>The oven or mixer with what it holds, e.g. "Oven 2 · 4 loaves"; null for a stage without equipment.</summary>
    public static string? Load(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return stage switch
        {
            { Loaves: { } loaves } => stage.EquipmentName is null ? DisplayFormat.Loaves(loaves) : $"{stage.EquipmentName} · {DisplayFormat.Loaves(loaves)}",
            { DoughWeightG: { } dough } => stage.EquipmentName is null ? L.T("{0} of dough", DisplayFormat.Grams(dough)) : $"{stage.EquipmentName} · {L.T("{0} of dough", DisplayFormat.Grams(dough))}",
            _ => null,
        };
    }

    /// <summary>What the oven or mixer holds, e.g. "4 loaves" or "994 g of dough".</summary>
    public static string? Amount(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return stage switch
        {
            { Loaves: { } loaves } => DisplayFormat.Loaves(loaves),
            { DoughWeightG: { } dough } => L.T("{0} of dough", DisplayFormat.Grams(dough)),
            _ => null,
        };
    }

    /// <summary>The oven or mixer alone, e.g. "Oven 2".</summary>
    public static string? Equipment(BatchStageDto stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return stage.EquipmentName ?? (stage.Loaves is not null ? L.T("Oven") : stage.DoughWeightG is not null ? L.T("Mixer") : null);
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

    /// <summary>What a photo or video is, for its button: "Video: how to fold".</summary>
    public static string MediaLabel(StageMediaDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var kind = item.IsVideo ? L.T("Video") : L.T("Photo");
        return item.Caption is null ? kind : $"{kind}: {item.Caption}";
    }

    /// <summary>How many videos and photos a stage has, e.g. "1 video · 2 photos".</summary>
    public static string MediaNote(IReadOnlyList<StageMediaDto> media)
    {
        ArgumentNullException.ThrowIfNull(media);
        var videos = media.Count(m => m.IsVideo);
        var photos = media.Count - videos;
        string?[] parts =
        [
            videos == 0 ? null : L.N(videos, "{0} video", "{0} videos"),
            photos == 0 ? null : L.N(photos, "{0} photo", "{0} photos"),
        ];
        return string.Join(" · ", parts.Where(p => p is not null));
    }

    /// <summary>Status word.</summary>
    public static string Status(string status) => status switch
    {
        StageStatuses.Running => L.T("Running"),
        StageStatuses.Done => L.C("Done", "stage"),
        StageStatuses.Skipped => L.T("Skipped"),
        _ => L.C("Planned", "stage"),
    };
}
