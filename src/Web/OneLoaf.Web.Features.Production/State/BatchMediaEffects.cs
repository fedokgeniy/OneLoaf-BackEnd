using Fluxor;
using OneLoaf.Web.Shared.State.Media;

namespace OneLoaf.Web.Features.Production.State;

/// <summary>The photos of the stages of a batch are downloaded when the batch arrives.</summary>
public sealed class BatchMediaEffects
{
    /// <summary>Asks for the photos that are not shown yet; a batch without media asks for nothing.</summary>
    [EffectMethod]
#pragma warning disable CA1822 // Fluxor calls effect methods on an instance.
    public Task HandleBatchLoaded(BatchLoaded action, IDispatcher dispatcher)
#pragma warning restore CA1822
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var media = action.Batch.Value?.Items.SelectMany(i => i.Stages).SelectMany(s => s.Media).ToList();
        if (media is { Count: > 0 })
        {
            dispatcher.Dispatch(new LoadStagePhotos(media));
        }

        return Task.CompletedTask;
    }
}
