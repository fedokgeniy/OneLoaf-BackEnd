using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.Features.Production.Components;

/// <summary>One line of a recipe lane beside a row of the plan.</summary>
/// <param name="Top">State of the line above the dot: none, lead, planned, running, done or skipped.</param>
/// <param name="Bottom">State of the line below the dot.</param>
/// <param name="Node">State of the dot; null when the row is not a stage of this recipe.</param>
public sealed record PlanLane(string Top, string Bottom, string? Node);

/// <summary>A row of the plan: a stage, or the finished stages folded into one row.</summary>
/// <param name="Stage">The stage; null for the folded row.</param>
/// <param name="Number">Number of the stage in the chosen order.</param>
/// <param name="Recipe">Title of the recipe of the stage.</param>
/// <param name="Finished">Finished stages the folded row stands for.</param>
/// <param name="Lanes">One lane per recipe shown beside the row.</param>
public sealed record PlanRow(BatchStageDto? Stage, int Number, string Recipe, int Finished, IReadOnlyList<PlanLane> Lanes);

/// <summary>A stage in the plan with its number and the recipe it belongs to.</summary>
/// <param name="Stage">The stage.</param>
/// <param name="Number">Number in the chosen order.</param>
/// <param name="ItemId">Batch item of the stage.</param>
/// <param name="Recipe">Title of the recipe.</param>
public sealed record PlanStage(BatchStageDto Stage, int Number, Guid ItemId, string Recipe);

/// <summary>
/// Lays the stages of a batch out as rows with recipe lanes. A lane is a line per recipe: a dot marks a stage of
/// that recipe, and the line between two dots takes the state of the upper stage, so a running stage shows how long
/// its recipe is busy. Only the order and the states sent by the API are used.
/// </summary>
public static class PlanRows
{
    private const string None = "none";
    private const string Lead = "lead";

    /// <summary>Builds the rows.</summary>
    /// <param name="stages">Stages in the order they are listed.</param>
    /// <param name="lanes">Batch items that get a lane, in lane order.</param>
    /// <param name="foldFinished">Finished stages are folded into one row at the top.</param>
    public static IReadOnlyList<PlanRow> Build(IReadOnlyList<PlanStage> stages, IReadOnlyList<Guid> lanes, bool foldFinished)
    {
        ArgumentNullException.ThrowIfNull(stages);
        ArgumentNullException.ThrowIfNull(lanes);
        var finished = stages.Count(s => IsFinished(s.Stage));
        var fold = foldFinished && finished > 0;
        var rows = new List<PlanStage?>();
        if (fold)
        {
            rows.Add(null);
        }

        rows.AddRange(fold ? stages.Where(s => !IsFinished(s.Stage)) : stages);
        var result = new List<PlanRow>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var index = i;
            var row = rows[i];
            var rowLanes = lanes.Select(lane => Lane(rows, index, lane)).ToList();
            result.Add(row is null
                ? new PlanRow(null, 0, string.Empty, finished, rowLanes)
                : new PlanRow(row.Stage, row.Number, row.Recipe, 0, rowLanes));
        }

        return result;
    }

    private static bool IsFinished(BatchStageDto stage) => stage.Status is StageStatuses.Done or StageStatuses.Skipped;

    private static bool IsNode(PlanStage? row, Guid lane) => row is null || row.ItemId == lane;

    private static string State(PlanStage? row) => row is null ? "done" : row.Stage.Status switch
    {
        StageStatuses.Running => "running",
        StageStatuses.Done => "done",
        StageStatuses.Skipped => "skipped",
        _ => "planned",
    };

    private static PlanLane Lane(List<PlanStage?> rows, int index, Guid lane)
    {
        var previous = -1;
        for (var k = index - 1; k >= 0; k--)
        {
            if (IsNode(rows[k], lane))
            {
                previous = k;
                break;
            }
        }

        var next = -1;
        for (var k = index + 1; k < rows.Count; k++)
        {
            if (IsNode(rows[k], lane))
            {
                next = k;
                break;
            }
        }

        var node = IsNode(rows[index], lane);
        var top = previous >= 0 ? (node || next >= 0 ? State(rows[previous]) : None) : node || next >= 0 ? Lead : None;
        var bottom = node
            ? next >= 0 ? State(rows[index]) : None
            : previous >= 0 ? (next >= 0 ? State(rows[previous]) : None) : next >= 0 ? Lead : None;
        return new PlanLane(top, bottom, node ? State(rows[index]) : null);
    }
}
