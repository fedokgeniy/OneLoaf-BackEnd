using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace OneLoaf.Web.Tour;

/// <summary>
/// Bridge to <c>wwwroot/js/tour.js</c>: the highlight layer of a step and the tour progress kept in
/// <c>localStorage</c> (non-sensitive). Only primitives and element references cross the interop boundary.
/// </summary>
public sealed class TourBridge(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./js/tour.js";
    private IJSObjectReference? _module;

    /// <summary>The stored progress, or an empty string.</summary>
    public async Task<string> ReadAsync() => await (await ModuleAsync()).InvokeAsync<string?>("read") ?? string.Empty;

    /// <summary>Stores the progress.</summary>
    public async Task WriteAsync(string progress) => await (await ModuleAsync()).InvokeVoidAsync("write", progress);

    /// <summary>
    /// Waits for the targets, scrolls to the first one, dims the rest of the page and calls <c>OnShown</c> on
    /// <paramref name="host"/>; <c>OnEscape</c> is called when Esc is pressed.
    /// </summary>
    public async Task ShowAsync<T>(ElementReference layer, ElementReference panel, IReadOnlyList<string> targets, DotNetObjectReference<T> host)
        where T : class =>
        await (await ModuleAsync()).InvokeVoidAsync("show", layer, panel, targets, host);

    /// <summary>Removes the highlight layer and its listeners.</summary>
    public async Task ClearAsync()
    {
        if (_module is not null)
        {
            await _module.InvokeVoidAsync("clear");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_module is null)
        {
            return;
        }

        try
        {
            await _module.InvokeVoidAsync("clear");
            await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
        }

        _module = null;
    }

    private async Task<IJSObjectReference> ModuleAsync() => _module ??= await js.InvokeAsync<IJSObjectReference>("import", ModulePath);
}
