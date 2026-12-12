using System.ComponentModel.DataAnnotations;
using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.Features.Recipes.Models;

/// <summary>One oven of the kitchen form.</summary>
public sealed class OvenForm
{
    /// <summary>Id of a saved oven; null for a new one.</summary>
    public Guid? Id { get; set; }

    /// <summary>Name shown in the plan of a batch.</summary>
    [Required(ErrorMessage = "Enter a name.")]
    [StringLength(100, ErrorMessage = "Use at most 100 characters.")]
    public string? Name { get; set; }

    /// <summary>Loaves per load; empty = not limited.</summary>
    [Range(1, 1000, ErrorMessage = "Enter 1 to 1000 loaves.")]
    public int? CapacityLoaves { get; set; }

    /// <summary>Power in kW (electricity cost).</summary>
    [Range(typeof(decimal), "0.1", "100", ParseLimitsInInvariantCulture = true, ErrorMessage = "Enter 0.1 to 100 kW.")]
    public decimal? PowerKw { get; set; }

    /// <summary>Minutes the oven needs to reach its working temperature.</summary>
    [Range(0, 600, ErrorMessage = "Enter 0 to 600 minutes.")]
    public int? PreheatMinutes { get; set; }
}

/// <summary>One dough mixer of the kitchen form.</summary>
public sealed class MixerForm
{
    /// <summary>Id of a saved mixer; null for a new one.</summary>
    public Guid? Id { get; set; }

    /// <summary>Name shown in the plan of a batch.</summary>
    [Required(ErrorMessage = "Enter a name.")]
    [StringLength(100, ErrorMessage = "Use at most 100 characters.")]
    public string? Name { get; set; }

    /// <summary>Dough per knead in kg.</summary>
    [Required(ErrorMessage = "Enter the bowl capacity.")]
    [Range(typeof(decimal), "0.1", "500", ParseLimitsInInvariantCulture = true, ErrorMessage = "Enter 0.1 to 500 kg.")]
    public decimal? BowlCapacityKg { get; set; }
}

/// <summary>Kitchen and cost settings form (US-13, US-47–49). Empty optional values leave that cost line out.</summary>
public sealed class KitchenForm
{
    /// <summary>Most ovens and most mixers of one kitchen (the limit of the API).</summary>
    public const int MaxEquipment = 10;

    /// <summary>Ovens of the kitchen.</summary>
    public List<OvenForm> Ovens { get; } = [];

    /// <summary>Dough mixers of the kitchen.</summary>
    public List<MixerForm> Mixers { get; } = [];

    /// <summary>Electricity price per kWh.</summary>
    [Range(typeof(decimal), "0", "100", ParseLimitsInInvariantCulture = true, ErrorMessage = "Enter 0 to 100.")]
    public decimal? ElectricityTariffPerKwh { get; set; }

    /// <summary>Packaging cost per loaf (US-47).</summary>
    [Required(ErrorMessage = "Enter the packaging cost (0 if none).")]
    [Range(typeof(decimal), "0", "1000", ParseLimitsInInvariantCulture = true, ErrorMessage = "Enter 0 to 1000.")]
    public decimal? PackagingCostPerLoaf { get; set; } = 0m;

    /// <summary>Expected loss in percent (US-48).</summary>
    [Required(ErrorMessage = "Enter the loss (0 if none).")]
    [Range(typeof(decimal), "0", "100", ParseLimitsInInvariantCulture = true, ErrorMessage = "Enter 0 to 100 %.")]
    public decimal? LossRatePercent { get; set; } = 0m;

    /// <summary>Labor rate per hour (US-49); empty = no labor line.</summary>
    [Range(typeof(decimal), "0", "10000", ParseLimitsInInvariantCulture = true, ErrorMessage = "Enter 0 to 10 000.")]
    public decimal? LaborRatePerHour { get; set; }

    /// <summary>Currency of all costs.</summary>
    [Required(ErrorMessage = "Choose a currency.")]
    public string? Currency { get; set; } = "EUR";

    /// <summary>IANA time zone, e.g. Europe/Vilnius (times of batches and reminders).</summary>
    [Required(ErrorMessage = "Enter the time zone.")]
    [StringLength(100, ErrorMessage = "Use at most 100 characters.")]
    public string? TimeZone { get; set; }

    /// <summary>From the saved settings, or defaults with the browser's time zone.</summary>
    public static KitchenForm From(KitchenSettingsDto? settings, string browserTimeZone)
    {
        if (settings is null)
        {
            return new KitchenForm { TimeZone = browserTimeZone };
        }

        var form = new KitchenForm
        {
            ElectricityTariffPerKwh = settings.ElectricityTariffPerKwh,
            PackagingCostPerLoaf = settings.PackagingCostPerLoaf,
            LossRatePercent = settings.LossRatePercent,
            LaborRatePerHour = settings.LaborRatePerHour,
            Currency = settings.Currency,
            TimeZone = settings.TimeZone,
        };
        form.Ovens.AddRange(settings.Ovens.Select(o => new OvenForm
        {
            Id = o.Id,
            Name = o.Name,
            CapacityLoaves = o.CapacityLoaves,
            PowerKw = o.PowerKw,
            PreheatMinutes = o.PreheatMinutes,
        }));
        form.Mixers.AddRange(settings.Mixers.Select(m => new MixerForm { Id = m.Id, Name = m.Name, BowlCapacityKg = m.BowlCapacityKg }));
        return form;
    }

    /// <summary>The request.</summary>
    public KitchenSettingsRequest ToRequest() => new(
        [.. Ovens.Select(o => new OvenRequest(o.Id, o.Name!.Trim(), o.CapacityLoaves, o.PowerKw, o.PreheatMinutes))],
        [.. Mixers.Select(m => new MixerRequest(m.Id, m.Name!.Trim(), m.BowlCapacityKg ?? 0m))],
        ElectricityTariffPerKwh, PackagingCostPerLoaf ?? 0m, LossRatePercent ?? 0m, LaborRatePerHour, Currency!, TimeZone!.Trim());
}
