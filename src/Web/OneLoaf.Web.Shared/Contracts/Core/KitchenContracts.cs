namespace OneLoaf.Web.Shared.Contracts.Core;

/// <summary>An oven of the kitchen: loaves per load, power and the time to reach the working temperature.</summary>
public sealed record OvenDto(Guid Id, string Name, int? CapacityLoaves, decimal? PowerKw, int? PreheatMinutes);

/// <summary>A dough mixer of the kitchen: dough per knead.</summary>
public sealed record MixerDto(Guid Id, string Name, decimal BowlCapacityKg);

/// <summary>An oven in <c>PUT /kitchen-settings</c>; <see cref="Id"/> is null for a new one.</summary>
public sealed record OvenRequest(Guid? Id, string Name, int? CapacityLoaves, decimal? PowerKw, int? PreheatMinutes);

/// <summary>A mixer in <c>PUT /kitchen-settings</c>; <see cref="Id"/> is null for a new one.</summary>
public sealed record MixerRequest(Guid? Id, string Name, decimal BowlCapacityKg);

/// <summary>Kitchen and cost settings (<c>GET /kitchen-settings</c>, US-13, US-47–49).</summary>
public sealed record KitchenSettingsDto(
    IReadOnlyList<OvenDto> Ovens,
    IReadOnlyList<MixerDto> Mixers,
    decimal? ElectricityTariffPerKwh,
    decimal PackagingCostPerLoaf,
    decimal LossRatePercent,
    decimal? LaborRatePerHour,
    string Currency,
    string TimeZone,
    DateTimeOffset UpdatedAt);

/// <summary><c>PUT /kitchen-settings</c> body; equipment that is not listed is removed.</summary>
public sealed record KitchenSettingsRequest(
    IReadOnlyList<OvenRequest> Ovens,
    IReadOnlyList<MixerRequest> Mixers,
    decimal? ElectricityTariffPerKwh,
    decimal PackagingCostPerLoaf,
    decimal LossRatePercent,
    decimal? LaborRatePerHour,
    string Currency,
    string TimeZone);
