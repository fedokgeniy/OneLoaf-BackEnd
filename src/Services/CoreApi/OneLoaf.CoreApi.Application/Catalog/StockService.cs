using OneLoaf.CoreApi.Application.Common;
using OneLoaf.CoreApi.Application.Kitchen;
using OneLoaf.CoreApi.Application.Reference;
using OneLoaf.SharedKernel.Exceptions;
using OneLoaf.SharedKernel.Security;

namespace OneLoaf.CoreApi.Application.Catalog;

/// <summary>
/// Stock of the ingredients of the current user: purchase records, corrections and the ledger. Batches and starter feedings
/// take from the stock in the database (<c>sp_apply_batch_stock</c>, <c>trg_starter_feedings_stock</c>).
/// </summary>
public sealed class StockService(
    IIngredientRepository ingredients, ReferenceGuard reference, KitchenSettingsService kitchen, TimeProvider timeProvider,
    ICurrentUser currentUser)
{
    /// <summary>Message when a correction does not change the stock.</summary>
    public const string NothingToAdjustMessage = "The stock already equals this quantity.";

    /// <summary>Page of the ledger, newest first.</summary>
    public async Task<PagedResult<StockMovementDto>> ListAsync(
        Guid ingredientId, StockMovementListQuery query, CancellationToken cancellationToken) =>
        await ingredients.ListMovementsAsync(currentUser.Id, ingredientId, query, cancellationToken)
        ?? throw new NotFoundException(IngredientService.NotFoundMessage);

    /// <summary>
    /// Stores what was bought: the price of the record date becomes the amount paid for packs x pack size. Unless the
    /// record is price only, the stock grows by that quantity and is kept from now on. Returns the ingredient as it is now.
    /// </summary>
    public async Task<IngredientDto> AddRecordAsync(Guid ingredientId, IngredientRecordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureOwnedAsync(ingredientId, cancellationToken);
        await reference.EnsureCurrencyAsync(request.Currency, "currency", cancellationToken);
        var normalized = request with { Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim() };
        await ingredients.AddRecordAsync(ingredientId, normalized, cancellationToken);
        return (await ingredients.GetAsync(currentUser.Id, ingredientId, cancellationToken))!;
    }

    /// <summary>Sets the stock to the counted quantity by writing the difference to the ledger.</summary>
    public async Task<StockMovementDto> AdjustAsync(Guid ingredientId, StockAdjustmentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureOwnedAsync(ingredientId, cancellationToken);
        var difference = request.ActualQuantity - await ingredients.GetStockAsync(ingredientId, cancellationToken);
        if (difference == 0)
        {
            throw ValidationFailures.For("actualQuantity", NothingToAdjustMessage);
        }

        var today = await kitchen.GetTodayAsync(timeProvider, cancellationToken);
        var id = await ingredients.AddAdjustmentAsync(ingredientId, difference, today, request.Note.Trim(), cancellationToken);
        return await ingredients.GetMovementAsync(id, cancellationToken);
    }

    private async Task EnsureOwnedAsync(Guid ingredientId, CancellationToken cancellationToken)
    {
        if (await ingredients.GetAsync(currentUser.Id, ingredientId, cancellationToken) is null)
        {
            throw new NotFoundException(IngredientService.NotFoundMessage);
        }
    }
}
