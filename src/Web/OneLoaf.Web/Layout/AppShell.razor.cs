using Fluxor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using OneLoaf.Web.Shared.Auth;
using OneLoaf.Web.Shared.Device;
using OneLoaf.Web.Shared.State.Connectivity;
using OneLoaf.Web.Shared.State.Display;
using OneLoaf.Web.Shared.Ui;
using OneLoaf.Web.Shared.Ui.Icons;
using OneLoaf.Web.Tour;

namespace OneLoaf.Web.Layout;

/// <summary>Code of the app shell.</summary>
public partial class AppShell
{
    private static readonly IReadOnlyList<SegmentOption<ThemePreference>> ThemeOptions =
    [
        new(ThemePreference.System, L.T("System"), IconName.Monitor),
        new(ThemePreference.Light, L.T("Light"), IconName.Sun),
        new(ThemePreference.Dark, L.T("Dark"), IconName.Moon),
    ];

    private bool _menuOpen;
    private bool _moreOpen;

    /// <summary>The page.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    [Inject] private IState<DisplayState> Display { get; set; } = default!;

    [Inject] private IState<SessionState> Session { get; set; } = default!;

    [Inject] private IState<ConnectivityState> Connectivity { get; set; } = default!;

    [Inject] private IDispatcher Dispatcher { get; set; } = default!;

    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private string SkipHref => Navigation.ToBaseRelativePath(Navigation.Uri).Split('#')[0] + "#main";

    private bool Collapsed => Display.Value.NavCollapsed;

    private string ShellClass =>
        "ol-shell app-shell"
        + (Collapsed ? " app-shell--collapsed" : string.Empty)
        + (Display.Value.Device.SizeClass == SizeClass.Unknown ? " app-shell--booting" : string.Empty);

    private string CollapseLabel => Collapsed ? L.T("Expand menu") : L.T("Collapse menu");

    private bool IsAdmin => Session.Value.User?.IsAdmin == true;

    private IEnumerable<NavDestination> MoreItems => IsAdmin ? NavDestinations.More.Append(NavDestinations.Admin) : NavDestinations.More;

    private bool MoreIsCurrent => MoreItems.Any(IsCurrent);

    private string Initials
    {
        get
        {
            var words = (Session.Value.User?.DisplayName ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return string.Concat(words.Take(2).Select(word => char.ToUpperInvariant(word[0])));
        }
    }

    /// <summary>True when the reported size class is one of <paramref name="classes"/>, or nothing was reported yet.</summary>
    private bool Shows(params SizeClass[] classes) =>
        Display.Value.Device.SizeClass == SizeClass.Unknown || classes.Contains(Display.Value.Device.SizeClass);

    private string NavClass(string baseClass, bool collapsed) =>
        baseClass + (collapsed ? " app-nav--collapsed" : string.Empty) + (_menuOpen ? " app-nav--open" : string.Empty);

    private bool IsCurrent(NavDestination destination) =>
        NavItem.IsCurrentPath(Navigation.ToBaseRelativePath(Navigation.Uri), destination.Href);

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        Navigation.LocationChanged += OnLocationChanged;
    }

    private void ToggleCollapsed() => Dispatcher.Dispatch(new SetNavCollapsed(!Collapsed));

    private void SetTheme(ThemePreference theme) => Dispatcher.Dispatch(new SetTheme(theme));

    private void ToggleMenu() => _menuOpen = !_menuOpen;

    private void CloseMenu() => _menuOpen = false;

    private void OpenMore() => _moreOpen = true;

    private void CloseMore() => _moreOpen = false;

    private void OnMenuKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            _menuOpen = false;
        }
    }

    private void TakeTour()
    {
        _menuOpen = false;
        _moreOpen = false;
        Dispatcher.Dispatch(new StartTour(TourBranch.Basic));
    }

    private void SignOut()
    {
        _menuOpen = false;
        _moreOpen = false;
        Dispatcher.Dispatch(new Logout());
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        _menuOpen = false;
        _moreOpen = false;
        InvokeAsync(StateHasChanged);
    }

    /// <inheritdoc />
    protected override ValueTask DisposeAsyncCore(bool disposing)
    {
        if (disposing)
        {
            Navigation.LocationChanged -= OnLocationChanged;
        }

        return base.DisposeAsyncCore(disposing);
    }
}
