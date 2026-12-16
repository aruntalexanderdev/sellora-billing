namespace Sellora.Domain.Entities;

/// <summary>Who confirmed a payment. Manual = the cashier; gateway providers (payment-gateway feature) are added without touching existing rows.</summary>
public enum PaymentProvider
{
    Manual,
    Razorpay,
    Cashfree,
    PhonePe,
}
