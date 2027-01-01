using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace OneLoaf.Web.Shared.Api;

/// <summary>
/// Typed access to one API over the shared handler pipeline. Returns <see cref="ApiResult{T}"/> /
/// <see cref="ApiResult"/> and never throws for an HTTP or network error. Paths are relative, without a leading slash
/// (<c>api/v1/recipes</c>). Only feature <c>Services</c> classes use it (architecture.md §2).
/// </summary>
public sealed partial class ApiClient(HttpClient http, ApiJsonOptions json, ILogger<ApiClient> logger)
{
    /// <summary>GET returning a body.</summary>
    public Task<ApiResult<T>> GetAsync<T>(string path, CancellationToken ct = default) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Get, path), ct);

    // The option the browser HTTP handler of Blazor WebAssembly reads for fetch() settings.
    private static readonly HttpRequestOptionsKey<IDictionary<string, object>> FetchOptions = new("WebAssemblyFetchOptions");

    /// <summary>POST with a body, returning a body.</summary>
    public Task<ApiResult<T>> PostAsync<TBody, T>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync<T>(WithBody(HttpMethod.Post, path, body), ct);

    /// <summary>POST with a body, no response body (204).</summary>
    public Task<ApiResult> PostAsync<TBody>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync(WithBody(HttpMethod.Post, path, body), ct);

    /// <summary>POST without a body and without a response body (e.g. logout).</summary>
    public Task<ApiResult> PostAsync(string path, CancellationToken ct = default) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Post, path), ct);

    /// <summary>PUT with a body, returning a body.</summary>
    public Task<ApiResult<T>> PutAsync<TBody, T>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync<T>(WithBody(HttpMethod.Put, path, body), ct);

    /// <summary>PUT with a JSON body and no response body (204).</summary>
    public Task<ApiResult> PutAsync<TBody>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync(WithBody(HttpMethod.Put, path, body), ct);

    /// <summary>POST without a request body, returning a body (e.g. complete a batch).</summary>
    public Task<ApiResult<T>> PostEmptyAsync<T>(string path, CancellationToken ct = default) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Post, path), ct);

    /// <summary>
    /// POST with a body, returning a body, with the browser's cookies for the API origin (sign-in: the API sets the
    /// refresh token cookie).
    /// </summary>
    public Task<ApiResult<T>> PostWithCookiesAsync<TBody, T>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync<T>(WithCookies(WithBody(HttpMethod.Post, path, body)), ct);

    /// <summary>
    /// POST with a body and without a response body, with the browser's cookies (password change: the API keeps the
    /// sign-in of this browser by its refresh token cookie).
    /// </summary>
    public Task<ApiResult> PostWithCookiesAsync<TBody>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync(WithCookies(WithBody(HttpMethod.Post, path, body)), ct);

    /// <summary>POST without a body, returning a body, with the browser's cookies (session refresh).</summary>
    public Task<ApiResult<T>> PostEmptyWithCookiesAsync<T>(string path, CancellationToken ct = default) =>
        SendAsync<T>(WithCookies(new HttpRequestMessage(HttpMethod.Post, path)), ct);

    /// <summary>POST without a body and without a response body, with the browser's cookies (sign-out).</summary>
    public Task<ApiResult> PostWithCookiesAsync(string path, CancellationToken ct = default) =>
        SendAsync(WithCookies(new HttpRequestMessage(HttpMethod.Post, path)), ct);

    /// <summary>PATCH with a body, returning a body.</summary>
    public Task<ApiResult<T>> PatchAsync<TBody, T>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync<T>(WithBody(HttpMethod.Patch, path, body), ct);

    /// <summary>PATCH with a body, no response body.</summary>
    public Task<ApiResult> PatchAsync<TBody>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync(WithBody(HttpMethod.Patch, path, body), ct);

    /// <summary>POST of a file as <c>multipart/form-data</c> (field <c>file</c>), returning a body (crumb photo, US-51).</summary>
    public Task<ApiResult<T>> PostFileAsync<T>(string path, Stream file, string fileName, string contentType, CancellationToken ct = default) =>
        PostFileAsync<T>(path, file, fileName, contentType, null, ct);

    /// <summary>POST of a file as <c>multipart/form-data</c> (field <c>file</c>) with text fields next to it, returning a body.</summary>
    public Task<ApiResult<T>> PostFileAsync<T>(
        string path, Stream file, string fileName, string contentType, IReadOnlyDictionary<string, string>? fields, CancellationToken ct = default)
    {
        var content = new MultipartFormDataContent();
        var part = new StreamContent(file);
        part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(part, "file", fileName);
        foreach (var (name, value) in fields ?? new Dictionary<string, string>())
        {
            content.Add(new StringContent(value), name);
        }

        return SendAsync<T>(new HttpRequestMessage(HttpMethod.Post, path) { Content = content }, ct);
    }

    /// <summary>PUT of a file as <c>multipart/form-data</c> (field <c>file</c>), no response body (photo of an ingredient or recipe).</summary>
    public Task<ApiResult> PutFileAsync(string path, Stream file, string fileName, string contentType, CancellationToken ct = default)
    {
        var content = new MultipartFormDataContent();
        var part = new StreamContent(file);
        part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(part, "file", fileName);
        return SendAsync(new HttpRequestMessage(HttpMethod.Put, path) { Content = content }, ct);
    }

    /// <summary>Absolute address of a path of this service, for an element that loads it by itself (a video player).</summary>
    public Uri Resolve(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new Uri(http.BaseAddress ?? throw new InvalidOperationException("The API client has no base address."), path.TrimStart('/'));
    }

    /// <summary>GET of binary content with its media type (photos, CSV export); the bearer token is sent as for JSON.</summary>
    public async Task<ApiResult<FileDownload>> DownloadAsync(string path, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path.TrimStart('/'));
        var (response, error) = await TrySendAsync(request, ct);
        using (response)
        {
            if (error is not null)
            {
                return ApiResult<FileDownload>.Fail(error);
            }

            var bytes = await response!.Content.ReadAsByteArrayAsync(ct);
            return ApiResult<FileDownload>.Ok(new FileDownload(
                bytes,
                response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream",
                response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')));
        }
    }

    /// <summary>DELETE, no response body.</summary>
    public Task<ApiResult> DeleteAsync(string path, CancellationToken ct = default) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Delete, path), ct);

    /// <summary>DELETE with a JSON body (e.g. the password of <c>DELETE /me</c>).</summary>
    public Task<ApiResult> DeleteAsync<TBody>(string path, TBody body, CancellationToken ct = default) =>
        SendAsync(WithBody(HttpMethod.Delete, path, body), ct);

    /// <summary>
    /// Asks the browser to send and store cookies for this request (fetch <c>credentials: "include"</c>). Only the auth
    /// endpoints need it: every other request is authorized by the bearer token alone.
    /// </summary>
    private static HttpRequestMessage WithCookies(HttpRequestMessage request)
    {
        request.Options.Set(FetchOptions, new Dictionary<string, object>(StringComparer.Ordinal) { ["credentials"] = "include" });
        return request;
    }

    private HttpRequestMessage WithBody<TBody>(HttpMethod method, string path, TBody body) =>
        new(method, path) { Content = JsonContent.Create(body, json.TypeInfo<TBody>()) };

    private async Task<ApiResult<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            var (response, error) = await TrySendAsync(request, ct);
            using (response)
            {
                if (error is not null)
                {
                    return ApiResult<T>.Fail(error);
                }

                try
                {
                    var value = await response!.Content.ReadFromJsonAsync(json.TypeInfo<T>(), ct);
                    return value is null
                        ? ApiResult<T>.Fail(ApiError.FromStatus(500, CorrelationIdOf(request)))
                        : ApiResult<T>.Ok(value);
                }
                catch (JsonException ex)
                {
                    LogUnreadableBody(logger, request.RequestUri?.AbsolutePath ?? string.Empty, ex.Message);
                    return ApiResult<T>.Fail(ApiError.FromStatus(500, CorrelationIdOf(request)));
                }
            }
        }
    }

    private async Task<ApiResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            var (response, error) = await TrySendAsync(request, ct);
            response?.Dispose();
            return error is null ? ApiResult.Ok : ApiResult.Fail(error);
        }
    }

    /// <summary>Sends the request; on failure returns the error built by the handlers or a network error.</summary>
    private async Task<(HttpResponseMessage? Response, ApiError? Error)> TrySendAsync(
        HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        }
        catch (HttpRequestException)
        {
            return (null, ApiError.Network(CorrelationIdOf(request)));
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout of the HttpClient, not a cancellation by the caller.
            return (null, ApiError.Network(CorrelationIdOf(request)));
        }

        if (response.IsSuccessStatusCode)
        {
            return (response, null);
        }

        var error = request.Options.TryGetValue(ApiRequestOptions.Error, out var attached)
            ? attached
            : ApiError.FromStatus((int)response.StatusCode, CorrelationIdOf(request));
        return (response, error);
    }

    private static string? CorrelationIdOf(HttpRequestMessage request) =>
        request.Options.TryGetValue(ApiRequestOptions.CorrelationId, out var id) ? id : null;

    [LoggerMessage(Level = LogLevel.Error, Message = "Response of {Path} could not be read: {Reason}")]
    private static partial void LogUnreadableBody(ILogger logger, string path, string reason);
}

/// <summary>Downloaded binary content.</summary>
/// <param name="Content">Bytes.</param>
/// <param name="ContentType">Media type, e.g. <c>image/png</c>.</param>
/// <param name="FileName">File name from <c>Content-Disposition</c>, if any.</param>
public sealed record FileDownload(byte[] Content, string ContentType, string? FileName)
{
    /// <summary>A <c>data:</c> URL for an <c>&lt;img&gt;</c>, so authenticated images need no token in the URL.</summary>
    public string ToDataUrl() => $"data:{ContentType};base64,{Convert.ToBase64String(Content)}";
}
