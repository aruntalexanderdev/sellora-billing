using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

public record CustomerDto(Guid Id, string Name, string? Phone, string? Address, bool IsWalkIn, bool IsActive,
    Guid? CountryId = null, string? CountryName = null, Guid? StateId = null, string? StateName = null,
    string? Gstin = null,
    // ---- R3b: the level the customer is billed at by default (the walk-in customer is always Retail).
    PriceLevel DefaultPriceLevel = PriceLevel.Retail);

public record UpsertCustomerRequest(
    [Required, MaxLength(150)] string Name,
    [MaxLength(20)] string? Phone,
    [MaxLength(250)] string? Address,
    Guid? CountryId = null,
    Guid? StateId = null,
    [MaxLength(20)] string? Gstin = null // PD-D28: 15-character GSTIN, trimmed and upper-cased; blank clears
    ,
    // R3b: POST null = Retail; PUT null = unchanged. The walk-in customer always uses Retail.
    PriceLevel? DefaultPriceLevel = null
);
