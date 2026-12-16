using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Sellora.Infrastructure.Payments;

/// <summary>Encrypts merchant keys at rest. Own Data Protection purpose, so an AI key payload can never be read as a gateway secret (and the reverse).</summary>
public interface IGatewaySecretProtector
{
    string Protect(string plaintext);

    bool TryUnprotect(string protectedPayload, out string plaintext);
}

/// <summary>Same pattern as the AI provider key protector, purpose <c>Sellora.Payments.GatewaySecret.v1</c>.</summary>
public sealed class GatewaySecretProtector(IDataProtectionProvider provider) : IGatewaySecretProtector
{
    public const string Purpose = "Sellora.Payments.GatewaySecret.v1";
    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public string Protect(string plaintext) => _protector.Protect(plaintext);

    public bool TryUnprotect(string protectedPayload, out string plaintext)
    {
        try
        {
            plaintext = _protector.Unprotect(protectedPayload);
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            plaintext = string.Empty;
            return false;
        }
    }

    /// <summary>The last 4 characters of a secret of 8+ characters, else null (a short secret would be revealed whole).</summary>
    public static string? Hint(string secret) => secret.Length >= 8 ? secret[^4..] : null;
}
