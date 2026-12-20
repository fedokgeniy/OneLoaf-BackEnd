using Microsoft.Extensions.DependencyInjection;
using OneLoaf.Web.Features.Library.Services;
using OneLoaf.Web.Shared.State;

namespace OneLoaf.Web.Features.Library;

/// <summary>Lazy-loading entry of the feature (ADR-F04): its effects get the typed API service created here.</summary>
public sealed class LibraryModule : IFeatureModule
{
    /// <inheritdoc />
    public IReadOnlyList<object> CreateServices(IServiceProvider services) =>
        [ActivatorUtilities.CreateInstance<LibraryApi>(services), ActivatorUtilities.CreateInstance<AdminApi>(services)];
}
