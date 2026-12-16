using Fluxor;
using OneLoaf.Web.Features.History.Services;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.State.Photos;

namespace OneLoaf.Web.Features.History.State;

/// <summary>Loads the cover photo of every listed bake into the shared photo cache.</summary>
public sealed class HistoryPhotoEffects(IHistoryApi api, IState<HistoryState> state, IState<PhotosState> photos)
{
    /// <summary>Covers of the first page.</summary>
    [EffectMethod]
    public Task HandleLoaded(HistoryLoaded action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        return LoadAsync(action.Query, action.List.Value?.Items ?? [], dispatcher);
    }

    /// <summary>Covers of the next page.</summary>
    [EffectMethod]
    public Task HandleMore(MoreHistoryLoaded action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        return LoadAsync(action.Query, action.Page.Items, dispatcher);
    }

    private async Task LoadAsync(HistoryQuery query, IEnumerable<BakeRecordSummaryDto> bakes, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (query != state.Value.Query)
        {
            return;
        }

        foreach (var bake in bakes)
        {
            if (bake.CoverPhotoId is not { } photoId)
            {
                continue;
            }

            var key = PhotoKeys.BakePhoto(photoId);
            if (photos.Value.For(key) is null
                && await api.GetPhotoAsync(bake.Id, photoId) is ApiResult<FileDownload>.Success { Value: var file })
            {
                dispatcher.Dispatch(new PhotoCached(key, file.ToDataUrl()));
            }
        }
    }
}
