namespace Sellora.Api.Contracts;

/// <summary>GET /api/v1/search. Groups appear only for types the caller may view (BR2) that returned rows or failed. Never contains contact data (BR16).</summary>
public record SearchResponse(SearchGroupDto[] Groups, bool Partial, Guid? BarcodeProductId);

public record SearchGroupDto(string Type, SearchItemDto[] Items, bool HasMore, bool Failed);

public record SearchItemDto(Guid Id, string Title, string? Subtitle, string? Badge, DateOnly? Date, decimal? Amount, string? CurrencyCode = null);
