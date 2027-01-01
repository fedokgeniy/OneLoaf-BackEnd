using Fluxor;
using Fluxor.Blazor.Web.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using OneLoaf.Web.Account;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Auth;
using OneLoaf.Web.Shared.Forms;
using OneLoaf.Web.Shared.State.Display;
using OneLoaf.Web.Shared.State.Notifications;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Pages;

/// <summary>Settings (US-04, US-29, US-50, adaptive UI): display, push reminders, account.</summary>
public partial class SettingsPage : FluxorComponent
{
    private static readonly IReadOnlyList<SegmentOption<ThemePreference>> ThemeOptions =
        [new(ThemePreference.Light, L.T("Light")), new(ThemePreference.Dark, L.T("Dark")), new(ThemePreference.System, L.T("System"))];

    private static readonly IReadOnlyList<SegmentOption<int>> ScaleOptions = [.. DisplayPreferences.Scales.Select(s => new SegmentOption<int>(s, $"{s}%"))];

    private PushStatus _push;
    private bool _pushBusy;
    private bool _testBusy;
    private ApiError? _pushError;
    private string? _exporting;
    private bool _deleteOpen;
    private bool _deleting;
    private string? _password;
    private string? _deleteError;
    private bool _passwordOpen;
    private bool _passwordBusy;
    private ChangePasswordForm _passwordForm = new();
    private ServerValidation? _passwordServer;
    private ApiError? _passwordError;

    [Inject] private IState<DisplayState> Display { get; set; } = default!;

    [Inject] private IState<SessionState> Session { get; set; } = default!;

    [Inject] private IDispatcher Dispatcher { get; set; } = default!;

    [Inject] private ISettingsService Settings { get; set; } = default!;

    [Inject] private IAccountAccess Account { get; set; } = default!;

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (firstRender)
        {
            _push = await Settings.GetPushStatusAsync();
            StateHasChanged();
        }
    }

    private async Task TogglePush(bool on)
    {
        _pushBusy = true;
        _pushError = null;
        try
        {
            if (on)
            {
                (_push, _pushError) = await Settings.EnablePushAsync();
            }
            else
            {
                _pushError = await Settings.DisablePushAsync();
                _push = await Settings.GetPushStatusAsync();
            }
        }
        catch (JSException)
        {
            _pushError = new ApiError(ApiErrorKind.Unknown, null, L.T("The browser could not change the reminders. Please try again."),
                null, new Dictionary<string, string[]>(), null, null);
        }
        finally
        {
            _pushBusy = false;
        }
    }

    private async Task SendTest()
    {
        _testBusy = true;
        var result = await Settings.SendTestPushAsync();
        _testBusy = false;
        Dispatcher.Dispatch(new ShowToast(result switch
        {
            ApiResult<Shared.Contracts.Notification.TestPushResponse>.Success { Value.Delivered: true } => Toast.Success(L.T("Test reminder sent")),
            ApiResult<Shared.Contracts.Notification.TestPushResponse>.Failure { Error: var error } => Toast.Error(error),
            _ => Toast.Warning(L.T("No device received the test. Turn reminders off and on again.")),
        }));
    }

    private async Task Export(string path, string fileName)
    {
        _exporting = path;
        var result = await Settings.ExportAsync(path, fileName);
        _exporting = null;
        if (result is ApiResult.Failure { Error: var error })
        {
            Dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
        }
    }

    private void OpenPassword()
    {
        _passwordForm = new ChangePasswordForm();
        _passwordError = null;
        _passwordOpen = true;
    }

    private async Task ChangePassword()
    {
        if (_passwordBusy)
        {
            return;
        }

        _passwordBusy = true;
        _passwordError = null;
        var result = await Account.ChangePasswordAsync(_passwordForm.CurrentPassword!, _passwordForm.Password!);
        _passwordBusy = false;
        switch (result)
        {
            case ApiResult.Failure { Error.Kind: ApiErrorKind.Forbidden }:
                _passwordServer!.DisplayFor(nameof(ChangePasswordForm.CurrentPassword), L.T("The current password is incorrect."));
                break;
            case ApiResult.Failure { Error: { Kind: ApiErrorKind.Validation } error }:
                _passwordError = _passwordServer!.Display(error.FieldErrors).Count > 0 ? error : null;
                break;
            case ApiResult.Failure { Error: var error }:
                _passwordError = error;
                break;
            default:
                _passwordOpen = false;
                Dispatcher.Dispatch(new ShowToast(Toast.Success(L.T("Your password is changed."))));
                break;
        }
    }

    private void OpenDelete()
    {
        _password = null;
        _deleteError = null;
        _deleteOpen = true;
    }

    private async Task DeleteAccount()
    {
        _deleteError = null;
        if (string.IsNullOrEmpty(_password))
        {
            _deleteError = L.T("Enter your password to confirm.");
            return;
        }

        if (_deleting)
        {
            return;
        }

        _deleting = true;
        var result = await Settings.DeleteAccountAsync(_password);
        _deleting = false;
        switch (result)
        {
            case ApiResult.Failure { Error.Kind: ApiErrorKind.Forbidden }:
                _deleteError = L.T("The password is incorrect.");
                break;
            case ApiResult.Failure { Error: var error }:
                _deleteError = error.Message;
                break;
            default:
                _deleteOpen = false;
                Dispatcher.Dispatch(new ShowToast(Toast.Info(L.T("Your account was deleted."))));
                Dispatcher.Dispatch(new Logout());
                break;
        }
    }
}
