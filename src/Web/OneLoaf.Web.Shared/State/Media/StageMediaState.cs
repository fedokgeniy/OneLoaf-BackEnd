using System.Collections.Immutable;
using Fluxor;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.State.Notifications;
using OneLoaf.Web.Shared.State.Photos;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Shared.State.Media;

/// <summary>
/// Photos and videos of recipe stages: the lists the recipe editor changes and the links the player of the batch
/// screen opens. The images themselves are kept in <see cref="PhotosState"/>.
/// </summary>
[FeatureState(Name = "StageMedia")]
public sealed record StageMediaState(
    ImmutableDictionary<Guid, ImmutableList<StageMediaDto>> ByStage,
    ImmutableDictionary<Guid, StageMediaLinkDto> Links,
    ImmutableHashSet<Guid> Failed,
    Guid? BusyStageId)
{
    private StageMediaState()
        : this(ImmutableDictionary<Guid, ImmutableList<StageMediaDto>>.Empty, ImmutableDictionary<Guid, StageMediaLinkDto>.Empty, [], null)
    {
    }

    /// <summary>Media of a stage as the editor last saw it.</summary>
    public IReadOnlyList<StageMediaDto> For(Guid stageId) => ByStage.GetValueOrDefault(stageId, []);

    /// <summary>The address a player opens for a video; null until the link has arrived and after it has expired.</summary>
    public string? LinkFor(Guid mediaId, DateTimeOffset now) =>
        Links.GetValueOrDefault(mediaId) is { } link && link.ExpiresAt > now ? link.Url : null;
}

/// <summary>A file chosen for a stage with its caption.</summary>
public sealed record StageMediaUpload(PhotoFile File, string? Caption);

/// <summary>Result: the media of a stage arrived with its recipe.</summary>
public sealed record StageMediaKnown(Guid StageId, IReadOnlyList<StageMediaDto> Media);

/// <summary>Intent: download the photos among these items that are not shown yet.</summary>
public sealed record LoadStagePhotos(IReadOnlyList<StageMediaDto> Media);

/// <summary>Intent: get a link for the player of a video.</summary>
public sealed record OpenStageVideo(Guid MediaId);

/// <summary>Result: the link of a video arrived.</summary>
public sealed record StageVideoLinkLoaded(Guid MediaId, StageMediaLinkDto Link);

/// <summary>Result: a photo or the link of a video could not be loaded.</summary>
public sealed record StageMediaLoadFailed(Guid MediaId);

/// <summary>Intent: upload a photo or a video to a stage.</summary>
public sealed record UploadStageMedia(Guid StageId, StageMediaUpload Upload);

/// <summary>Result: the file was stored.</summary>
public sealed record StageMediaUploaded(Guid StageId, StageMediaDto Media);

/// <summary>Intent: delete a photo or a video of a stage.</summary>
public sealed record RemoveStageMedia(Guid StageId, Guid MediaId);

/// <summary>Result: the file was deleted.</summary>
public sealed record StageMediaRemoved(Guid StageId, Guid MediaId);

/// <summary>Result: an upload or a removal failed.</summary>
public sealed record StageMediaFailed(Guid StageId);

/// <summary>Reducers of <see cref="StageMediaState"/>.</summary>
public static class StageMediaReducers
{
    /// <summary>The list of a stage as the API sent it.</summary>
    [ReducerMethod]
    public static StageMediaState OnKnown(StageMediaState state, StageMediaKnown action) =>
        state with { ByStage = state.ByStage.SetItem(action.StageId, [.. action.Media]) };

    /// <summary>Photos are asked for again: their failures are forgotten.</summary>
    [ReducerMethod]
    public static StageMediaState OnLoadPhotos(StageMediaState state, LoadStagePhotos action) =>
        state with { Failed = state.Failed.Except(action.Media.Select(m => m.Id)) };

    /// <summary>A link is asked for again: its failure is forgotten.</summary>
    [ReducerMethod]
    public static StageMediaState OnOpenVideo(StageMediaState state, OpenStageVideo action) =>
        state with { Failed = state.Failed.Remove(action.MediaId) };

    /// <summary>A photo or a link did not arrive.</summary>
    [ReducerMethod]
    public static StageMediaState OnLoadFailed(StageMediaState state, StageMediaLoadFailed action) =>
        state with { Failed = state.Failed.Add(action.MediaId) };

    /// <summary>A link arrived.</summary>
    [ReducerMethod]
    public static StageMediaState OnLink(StageMediaState state, StageVideoLinkLoaded action) =>
        state with { Links = state.Links.SetItem(action.MediaId, action.Link) };

    /// <summary>An upload runs.</summary>
    [ReducerMethod]
    public static StageMediaState OnUpload(StageMediaState state, UploadStageMedia action) => state with { BusyStageId = action.StageId };

    /// <summary>A removal runs.</summary>
    [ReducerMethod]
    public static StageMediaState OnRemove(StageMediaState state, RemoveStageMedia action) => state with { BusyStageId = action.StageId };

    /// <summary>The new file joins the list of its stage.</summary>
    [ReducerMethod]
    public static StageMediaState OnUploaded(StageMediaState state, StageMediaUploaded action) => state with
    {
        ByStage = state.ByStage.SetItem(action.StageId, state.ByStage.GetValueOrDefault(action.StageId, []).Add(action.Media)),
        BusyStageId = null,
    };

    /// <summary>The file leaves the list of its stage.</summary>
    [ReducerMethod]
    public static StageMediaState OnRemoved(StageMediaState state, StageMediaRemoved action) => state with
    {
        ByStage = state.ByStage.SetItem(action.StageId, state.ByStage.GetValueOrDefault(action.StageId, []).RemoveAll(m => m.Id == action.MediaId)),
        Links = state.Links.Remove(action.MediaId),
        BusyStageId = null,
    };

    /// <summary>A command failed.</summary>
    [ReducerMethod(typeof(StageMediaFailed))]
    public static StageMediaState OnFailed(StageMediaState state) => state with { BusyStageId = null };
}

/// <summary>Side effects of <see cref="StageMediaState"/>.</summary>
public sealed class StageMediaEffects(IStageMediaApi api, IState<PhotosState> photos, IState<StageMediaState> state, TimeProvider time)
{
    private static readonly TimeSpan LinkMargin = TimeSpan.FromMinutes(5);
    private readonly HashSet<Guid> _loading = [];

    /// <summary>Downloads each photo once; a failed photo is marked so the viewer can offer to try again.</summary>
    [EffectMethod]
    public async Task HandleLoadPhotos(LoadStagePhotos action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        foreach (var item in action.Media.Where(m => !m.IsVideo && photos.Value.For(PhotoKeys.StageMedia(m.Id)) is null))
        {
            if (!_loading.Add(item.Id))
            {
                continue;
            }

            if (await api.DownloadAsync(item.Id) is ApiResult<FileDownload>.Success { Value: var file })
            {
                dispatcher.Dispatch(new PhotoCached(PhotoKeys.StageMedia(item.Id), file.ToDataUrl()));
            }
            else
            {
                dispatcher.Dispatch(new StageMediaLoadFailed(item.Id));
            }

            _loading.Remove(item.Id);
        }
    }

    /// <summary>Asks for a link unless the one in the state still works for a while.</summary>
    [EffectMethod]
    public async Task HandleOpenVideo(OpenStageVideo action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value.Links.TryGetValue(action.MediaId, out var known) && known.ExpiresAt - time.GetUtcNow() > LinkMargin)
        {
            return;
        }

        switch (await api.CreateLinkAsync(action.MediaId))
        {
            case ApiResult<StageMediaLinkDto>.Success { Value: var link }:
                dispatcher.Dispatch(new StageVideoLinkLoaded(action.MediaId, link));
                break;
            case ApiResult<StageMediaLinkDto>.Failure:
                dispatcher.Dispatch(new StageMediaLoadFailed(action.MediaId));
                break;
        }
    }

    /// <summary>Uploads the file; a photo is shown at once from the bytes the page already has.</summary>
    [EffectMethod]
    public async Task HandleUpload(UploadStageMedia action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.UploadAsync(action.StageId, action.Upload.File, action.Upload.Caption))
        {
            case ApiResult<StageMediaDto>.Success { Value: var media }:
                if (!media.IsVideo)
                {
                    dispatcher.Dispatch(new PhotoCached(PhotoKeys.StageMedia(media.Id),
                        new FileDownload(action.Upload.File.Content, media.ContentType, action.Upload.File.FileName).ToDataUrl()));
                }

                dispatcher.Dispatch(new StageMediaUploaded(action.StageId, media));
                dispatcher.Dispatch(new ShowToast(Toast.Success(media.IsVideo ? L.T("Video saved") : L.T("Photo saved"))));
                break;
            case ApiResult<StageMediaDto>.Failure { Error: var error }:
                dispatcher.Dispatch(new StageMediaFailed(action.StageId));
                dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
                break;
        }
    }

    /// <summary>Deletes the file.</summary>
    [EffectMethod]
    public async Task HandleRemove(RemoveStageMedia action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.DeleteAsync(action.MediaId))
        {
            case ApiResult.Failure { Error: var error }:
                dispatcher.Dispatch(new StageMediaFailed(action.StageId));
                dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
                break;
            default:
                dispatcher.Dispatch(new PhotoCached(PhotoKeys.StageMedia(action.MediaId), null));
                dispatcher.Dispatch(new StageMediaRemoved(action.StageId, action.MediaId));
                dispatcher.Dispatch(new ShowToast(Toast.Success(L.T("Removed"))));
                break;
        }
    }
}
