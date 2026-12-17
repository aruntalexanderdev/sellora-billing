namespace Sellora.Domain.Entities;

/// <summary>R3b: the price level a selling price is set for and a sale is billed at. A fixed set; stored as its name (varchar(16)) and guarded by a CHECK on every column that holds it.</summary>
public enum PriceLevel
{
    /// <summary>The default level. Every pre-R3b price and customer is Retail; it is also the last fallback when a level has no price.</summary>
    Retail,
    /// <summary>Trade / bulk price.</summary>
    Wholesale,
    /// <summary>Negotiated or special-customer price.</summary>
    Special,
}

/// <summary>R3b: where a sales line's list price came from. Set only together with the line's PriceLevel.</summary>
public enum PriceScope
{
    /// <summary>The company-wide price (SellingPrice.BranchId NULL).</summary>
    Company,
    /// <summary>A price set for the invoice's branch.</summary>
    Branch,
}
