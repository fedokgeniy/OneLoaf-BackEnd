using Fluxor;
using Microsoft.AspNetCore.Components;
using OneLoaf.Web.Home;
using OneLoaf.Web.Shared.Auth;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Contracts.Notification;
using OneLoaf.Web.Shared.Formatting;
using OneLoaf.Web.Shared.Localization;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.Ui.Icons;

namespace OneLoaf.Web.Pages;

/// <summary>Home: reminders of the next 24 hours, the batch in progress or the next one, starters (Home-* boards).</summary>
public partial class HomePage
{
    /// <summary>How often Home is loaded again while it stays open.</summary>
    private static readonly TimeSpan ReloadEvery = TimeSpan.FromMinutes(5);

    private readonly CancellationTokenSource _leaving = new();
    private DateTimeOffset _reloadedAt;

    [Inject] private IState<SessionState> Session { get; set; } = null!;

    [Inject] private IState<HomeState> State { get; set; } = null!;

    [Inject] private IDispatcher Dispatcher { get; set; } = null!;

    [Inject] private TimeProvider Time { get; set; } = null!;

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        if (State.Value.Data is not Loadable<HomeData>.Loading)
        {
            Reload();
        }
        else
        {
            _reloadedAt = Time.GetUtcNow();
        }

        _ = TickAsync(_leaving.Token);
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore(bool disposing)
    {
        if (disposing)
        {
            await _leaving.CancelAsync();
            _leaving.Dispose();
        }

        await base.DisposeAsyncCore(disposing);
    }

    /// <summary>Every minute the times on the page move on; every five minutes Home is loaded again.</summary>
    private async Task TickAsync(CancellationToken leaving)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), Time);
            while (await timer.WaitForNextTickAsync(leaving))
            {
                if (!Busy && Time.GetUtcNow() - _reloadedAt >= ReloadEvery)
                {
                    Reload();
                }

                await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static bool IsFinished(BatchStageDto stage) => stage.Status is StageStatuses.Done or StageStatuses.Skipped;

    private static string? SegmentClass(BatchStageDto stage) =>
        IsFinished(stage) ? "is-done" : stage.Status == StageStatuses.Running ? "is-running" : null;

    private static string BatchLine(BatchDto batch, BatchStageDto current)
    {
        var recipe = batch.Items.FirstOrDefault(i => i.Stages.Contains(current))?.RecipeTitle;
        return recipe is null || recipe == batch.Name ? batch.Name : $"{batch.Name}, {recipe}";
    }

    private static IconName ReminderIcon(ReminderDto reminder) => reminder.Kind switch
    {
        "oven_preheat" => IconName.Oven,
        "starter_feeding" => IconName.Starter,
        _ => reminder.StarterId is not null ? IconName.Starter : IconName.Bell,
    };

    private string Greeting => L.T("Hello, {0}", Session.Value.User?.DisplayName ?? L.T("baker"));

    private bool Busy => State.Value.Data is Loadable<HomeData>.Loading;

    private void Reload()
    {
        _reloadedAt = Time.GetUtcNow();
        Dispatcher.Dispatch(new LoadHome());
    }

    private string Today() => L.T("Today, {0}", Time.GetLocalNow().ToString("ddd d MMM", L.Dates));

    private int MinutesUntil(DateTimeOffset moment) =>
        Math.Max(0, (int)Math.Ceiling((moment - Time.GetUtcNow()).TotalMinutes));

    private bool IsOverdue(StarterDto starter) =>
        starter is { IsActive: true, LastFedAt: not null, NextFeedingAt: { } next } && next < Time.GetUtcNow();

    private bool IsOverrun(BatchDto batch, BatchStageDto stage) =>
        batch.PausedAt is null && stage.Status == StageStatuses.Running && stage.PlannedEndMaxAt <= Time.GetUtcNow();

    private string Moment(DateTimeOffset value) =>
        value.ToLocalTime().Date == Time.GetLocalNow().Date ? DisplayFormat.Time(value) : DisplayFormat.DayTime(value);

    private string StarterFact(StarterDto starter) => starter switch
    {
        { IsActive: false } => L.T("Resting"),
        { LastFedAt: null } => L.T("Not fed yet"),
        { ExpectedPeakAt: { } peak } when peak > Time.GetUtcNow() => L.T("Peak {0}", Moment(peak)),
        { NextFeedingAt: { } next } => L.T("Feed {0}", Moment(next)),
        _ => L.T("Fed {0}", Moment(starter.LastFedAt.GetValueOrDefault())),
    };
}
