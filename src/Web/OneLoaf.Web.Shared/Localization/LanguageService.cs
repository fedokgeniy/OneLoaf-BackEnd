using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace OneLoaf.Web.Shared.Localization;

/// <summary>
/// Chooses the interface language: the stored choice, else the browser language, else English. The choice is a
/// non-sensitive preference kept in <c>localStorage</c>; <c>index.html</c> reads it first to set the page language.
/// </summary>
public sealed class LanguageService(IJSRuntime js, NavigationManager navigation)
{
    private const string StorageKey = "oneloaf.language";

    /// <summary>Loads the texts of the user's language; call once before the app renders.</summary>
    public async Task InitializeAsync()
    {
        var language = Language.Find(await ReadAsync());
        L.Use(Translations.Load(language));
    }

    /// <summary>Stores the choice and reloads the page in the new language.</summary>
    public async Task ChangeAsync(Language language)
    {
        ArgumentNullException.ThrowIfNull(language);
        if (language == L.Language)
        {
            return;
        }

        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", StorageKey, language.Code);
        }
        catch (JSException)
        {
            // localStorage is unavailable (privacy mode): the choice cannot be kept, so nothing changes.
            return;
        }

        navigation.NavigateTo(navigation.Uri, forceLoad: true);
    }

    private async Task<string?> ReadAsync()
    {
        try
        {
            return await js.InvokeAsync<string?>("oneloafLanguage");
        }
        catch (JSException)
        {
            return null;
        }
    }
}
