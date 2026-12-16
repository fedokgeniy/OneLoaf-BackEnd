using Fluxor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using OneLoaf.Web.Features.Recipes.Models;
using OneLoaf.Web.Features.Recipes.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Forms;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Features.Recipes.Pages;

/// <summary>
/// <c>/settings/kitchen</c> (US-13, US-47–49): the ovens and the mixers as rows edited in place and reordered by
/// dragging or from the menu of a row, and the cost settings. One Save sends everything; what blocks it is listed
/// above the form and shown at the field, server errors included.
/// </summary>
public sealed partial class KitchenPage
{
    private static readonly string[] OvenFields =
        [nameof(OvenForm.Name), nameof(OvenForm.CapacityLoaves), nameof(OvenForm.PowerKw), nameof(OvenForm.PreheatMinutes)];

    private static readonly string[] MixerFields = [nameof(MixerForm.Name), nameof(MixerForm.BowlCapacityKg)];

    private static readonly (string Field, string Label)[] CostFields =
    [
        (nameof(KitchenForm.Currency), "Currency"),
        (nameof(KitchenForm.ElectricityTariffPerKwh), "Electricity"),
        (nameof(KitchenForm.PackagingCostPerLoaf), "Packaging per loaf"),
        (nameof(KitchenForm.LossRatePercent), "Expected loss"),
        (nameof(KitchenForm.LaborRatePerHour), "Labor rate"),
        (nameof(KitchenForm.TimeZone), "Time zone"),
    ];

    private static readonly Lazy<IReadOnlyList<string>> Zones =
        new(() => [.. TimeZoneInfo.GetSystemTimeZones().Select(zone => zone.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);

    private readonly Dictionary<object, ElementReference> _rows = [];
    private readonly Dictionary<string, ElementReference> _cells = [];
    private KitchenForm? _form;
    private EditContext? _context;
    private ServerValidation? _server;
    private IReadOnlyList<SelectOption> _zoneOptions = [];
    private List<Issue> _issues = [];
    private string? _issuesReference;
    private ApiError? _saveError;
    private bool _dirty;
    private ElementReference _ovenList;
    private ElementReference _mixerList;
    private IJSObjectReference? _reorder;
    private DotNetObjectReference<KitchenPage>? _self;
    private bool _reorderAttached;

    [Inject]
    private IState<KitchenState> State { get; set; } = default!;

    [Inject]
    private IDispatcher Dispatcher { get; set; } = default!;

    [Inject]
    private IJSRuntime JS { get; set; } = default!;

    /// <summary>An oven was dragged from one position to another.</summary>
    [JSInvokable]
    public void ReorderOvens(int from, int to) => Reorder(_form?.Ovens, from, to);

    /// <summary>A mixer was dragged from one position to another.</summary>
    [JSInvokable]
    public void ReorderMixers(int from, int to) => Reorder(_form?.Mixers, from, to);

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        SubscribeToAction<KitchenLoaded>(a =>
        {
            if (a.Data is Loadable<KitchenData>.Loaded { Data: var data })
            {
                SetForm(data.Settings);
            }
        });
        SubscribeToAction<KitchenSaveFailed>(a => ShowServerError(a.Error));
        SubscribeToAction<KitchenSaved>(a => SetForm(a.Settings));
        Dispatcher.Dispatch(new LoadKitchen());
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (_reorderAttached || _form is null || State.Value.Data is not Loadable<KitchenData>.Loaded)
        {
            return;
        }

        _reorderAttached = true;
        try
        {
            _reorder ??= await JS.InvokeAsync<IJSObjectReference>("import", "./_content/OneLoaf.Web.Features.Recipes/reorder.js");
            _self ??= DotNetObjectReference.Create(this);
            await _reorder.InvokeVoidAsync("attach", _ovenList, _self, nameof(ReorderOvens));
            await _reorder.InvokeVoidAsync("attach", _mixerList, _self, nameof(ReorderMixers));
        }
        catch (JSException)
        {
            // Dragging is an extra: the menu of every row still moves it.
        }
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore(bool disposing)
    {
        _self?.Dispose();
        if (_reorder is not null)
        {
            try
            {
                await _reorder.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The page is gone with the circuit.
            }
        }

        await base.DisposeAsyncCore(disposing);
    }

    private static List<SelectOption> CurrencyOptions(KitchenData data) =>
        data.Currencies.Count == 0 ? [new SelectOption("EUR", "EUR")] : data.Currencies.Select(c => new SelectOption(c.Code, $"{c.Code} · {L.T(c.Name)}")).ToList();

    private static string Named(string? name, string fallback, int index) =>
        string.IsNullOrWhiteSpace(name) ? L.T(fallback, index + 1) : name;

    private static string NextName(IEnumerable<string?> taken, string kind)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(kind))
        {
            return kind;
        }

        var number = 2;
        while (names.Contains($"{kind} {number}"))
        {
            number++;
        }

        return $"{kind} {number}";
    }

    private void SetForm(KitchenSettingsDto? settings)
    {
        _form = KitchenForm.From(settings, TimeZoneInfo.Local.Id);
        if (settings is null)
        {
            _form.Ovens.Add(new OvenForm { Name = L.T("Oven") });
        }

        var zones = Zones.Value;
        _zoneOptions = [.. (string.IsNullOrEmpty(_form.TimeZone) || zones.Contains(_form.TimeZone) ? zones : zones.Prepend(_form.TimeZone))
            .Select(zone => new SelectOption(zone, zone))];
        _context = new EditContext(_form);
        _context.OnFieldChanged += (_, _) =>
        {
            _dirty = true;
            StateHasChanged();
        };
        _rows.Clear();
        _cells.Clear();
        _issues = [];
        _issuesReference = null;
        _saveError = null;
        _dirty = false;
        _reorderAttached = false;
    }

    private void AddOven()
    {
        _form?.Ovens.Add(new OvenForm { Name = NextName(_form.Ovens.Select(o => o.Name), L.T("Oven")) });
        _dirty = true;
    }

    private void AddMixer()
    {
        _form?.Mixers.Add(new MixerForm { Name = NextName(_form.Mixers.Select(m => m.Name), L.T("Mixer")) });
        _dirty = true;
    }

    private void Move<T>(List<T> list, int index, int offset)
    {
        var target = index + offset;
        if (target < 0 || target >= list.Count)
        {
            return;
        }

        (list[index], list[target]) = (list[target], list[index]);
        _dirty = true;
    }

    private void Remove<T>(List<T> list, T line)
        where T : notnull
    {
        list.Remove(line);
        _rows.Remove(line);
        _dirty = true;
    }

    private void Reorder<T>(List<T>? list, int from, int to)
    {
        if (list is null || from == to || from < 0 || to < 0 || from >= list.Count || to >= list.Count)
        {
            return;
        }

        var line = list[from];
        list.RemoveAt(from);
        list.Insert(to, line);
        _dirty = true;
        StateHasChanged();
    }

    private void Save()
    {
        if (State.Value.Busy || _form is null)
        {
            return;
        }

        _issues = [];
        _issuesReference = null;
        _saveError = null;
        Dispatcher.Dispatch(new SaveKitchen(_form.ToRequest()));
    }

    /// <summary>Lists every field that blocks the save.</summary>
    private void ShowIssues()
    {
        _saveError = null;
        _issues = [];
        if (_form is null || _context is null)
        {
            return;
        }

        for (var i = 0; i < _form.Ovens.Count; i++)
        {
            AddRowIssues(_form.Ovens[i], OvenFields, Named(_form.Ovens[i].Name, "Oven {0}", i));
        }

        for (var i = 0; i < _form.Mixers.Count; i++)
        {
            AddRowIssues(_form.Mixers[i], MixerFields, Named(_form.Mixers[i].Name, "Mixer {0}", i));
        }

        foreach (var (field, label) in CostFields)
        {
            foreach (var message in Messages(_form, [field]))
            {
                _issues.Add(new Issue($"{L.T(label)}: {message}", _cells.TryGetValue(field, out var cell) ? () => cell.FocusAsync().AsTask() : null));
            }
        }
    }

    private void AddRowIssues(object line, string[] fields, string name)
    {
        foreach (var message in Messages(line, fields))
        {
            _issues.Add(new Issue($"{name}: {message}", _rows.TryGetValue(line, out var row) ? () => row.FocusAsync().AsTask() : null));
        }
    }

    private IEnumerable<string> Messages(object model, string[] fields) =>
        fields.Select(field => string.Join(" ", _context!.GetValidationMessages(new FieldIdentifier(model, field)))).Where(text => text.Length > 0);

    private void ShowServerError(ApiError error)
    {
        if (error.Kind == ApiErrorKind.Validation && _server is not null)
        {
            var unmatched = _server.Display(error.FieldErrors);
            ShowIssues();
            _issues.AddRange(unmatched.Select(message => new Issue(message, null)));
            _issuesReference = error.CorrelationId;
            if (_issues.Count == 0)
            {
                _saveError = error;
            }
        }
        else
        {
            _issues = [];
            _saveError = error;
        }

        StateHasChanged();
    }

    private sealed record Issue(string Text, Func<Task>? Focus);
}
