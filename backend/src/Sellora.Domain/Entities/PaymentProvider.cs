namespace Sellora.Domain.Entities;

/// <summary>Who confirmed a payment. Manual = the cashier; a gateway can be added later without touching existing rows.</summary>
public enum PaymentProvider
{
    Manual,
}
