namespace Sellora.Domain.Entities;

/// <summary>Card network printed on a card payment's slip; optional information (CB-D2). Persisted as a string.</summary>
public enum CardNetwork
{
    Visa,
    Mastercard,
    RuPay,
    Amex,
    Diners,
    Other,
}
