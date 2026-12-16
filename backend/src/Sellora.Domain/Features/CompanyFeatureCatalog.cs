namespace Sellora.Domain.Features;

/// <summary>A feature a platform administrator can switch on per company.</summary>
public sealed record CompanyFeatureDefinition(string Code, string Label, string Description);

/// <summary>The closed list of codes allowed in <c>CompanyFeatures.FeatureCode</c> (GS-D14). Adding a feature = adding an entry here.</summary>
public static class CompanyFeatureCatalog
{
    public const string GlobalSearch = "GlobalSearch";
    public const string PaymentGateway = "PaymentGateway";

    public static readonly IReadOnlyList<CompanyFeatureDefinition> All =
    [
        new(GlobalSearch, "Global search",
            "Header search bar and command palette that finds documents, customers, suppliers and products across the modules the user may view."),
        new(PaymentGateway, "Payment gateway",
            "Gateway UPI QR, payment links and card payments with automatic confirmation through the company's own merchant account."),
    ];

    public static bool IsKnown(string? code) => code is not null && All.Any(f => f.Code == code);

    public static CompanyFeatureDefinition? Find(string? code) => All.FirstOrDefault(f => f.Code == code);
}
