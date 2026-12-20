using System.Text.RegularExpressions;
using Fluxor;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using OneLoaf.Web.Layout;
using OneLoaf.Web.Shared.Device;
using OneLoaf.Web.Shared.State.Display;

namespace OneLoaf.Web.Tour;

/// <summary>Code of the tour.</summary>
public partial class TourHost
{
    private const int MaxQuestionLength = 500;

    private ElementReference _layer;
    private ElementReference _panel;
    private DotNetObjectReference<TourHost>? _self;
    private string? _shown;
    private string? _draft;

    [Inject] private IState<TourState> State { get; set; } = default!;

    [Inject] private IState<DisplayState> Display { get; set; } = default!;

    [Inject] private IDispatcher Dispatcher { get; set; } = default!;

    [Inject] private TourBridge Bridge { get; set; } = default!;

    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private TourStep Step => State.Value.Steps[State.Value.Index];

    private bool IsLast => State.Value.Index == TourScript.Count(State.Value.Branch) - 1;

    private bool IsCompact => Display.Value.Device.SizeClass is SizeClass.Compact or SizeClass.Watch;

    private string StepLabel => L.T("Step {0} of {1}", State.Value.Index + 1, TourScript.Count(State.Value.Branch));

    /// <summary>Called by <c>tour.js</c> when the elements of the step are highlighted.</summary>
    [JSInvokable]
    public void OnShown(int found) => Dispatcher.Dispatch(new TourStepShown());

    /// <summary>Called by <c>tour.js</c> on Esc.</summary>
    [JSInvokable]
    public void OnEscape() => End();

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        Dispatcher.Dispatch(new RestoreTour());
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        var state = State.Value;
        if (state.Status != TourStatus.Running)
        {
            if (_shown is not null)
            {
                _shown = null;
                await Bridge.ClearAsync();
            }

            return;
        }

        var step = Step;
        var targets = IsCompact && step.CompactTargets is not null ? step.CompactTargets : step.Targets;
        var key = $"{state.Branch}|{state.Index}|{step.Route}|{string.Join(',', targets)}";
        if (key == _shown)
        {
            return;
        }

        _shown = key;
        _self ??= DotNetObjectReference.Create(this);
        await Bridge.ShowAsync(_layer, _panel, targets, _self);
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore(bool disposing)
    {
        if (disposing)
        {
            await Bridge.ClearAsync();
            _self?.Dispose();
        }

        await base.DisposeAsyncCore(disposing);
    }

    private static IEnumerable<(string Text, string? Number)> Parts(string text)
    {
        var position = 0;
        foreach (Match match in NumberRegex().Matches(text))
        {
            yield return (text[position..match.Index], null);
            yield return (string.Empty, match.Groups[1].Value);
            position = match.Index + match.Length;
        }

        yield return (text[position..], null);
    }

    [GeneratedRegex(@"\((\d)\)")]
    private static partial Regex NumberRegex();

    private void Start(TourBranch branch) => Dispatcher.Dispatch(new StartTour(branch));

    private void Go(int index)
    {
        _draft = null;
        Dispatcher.Dispatch(new GoToTourStep(index));
    }

    private void Pause() => Dispatcher.Dispatch(new PauseTour());

    private void Resume() => Dispatcher.Dispatch(new ResumeTour());

    private void End() => Dispatcher.Dispatch(new EndTour());

    private void Ask(string question) => Dispatcher.Dispatch(new AskTourQuestion(question));

    private void AskDraft()
    {
        if (string.IsNullOrWhiteSpace(_draft) || State.Value.Asking || State.Value.UsedUpLimit is not null)
        {
            return;
        }

        Ask(_draft.Trim());
        _draft = null;
    }

    private void PlanFirstBake()
    {
        End();
        Navigation.NavigateTo(NavDestinations.Assistant.Href);
    }
}
