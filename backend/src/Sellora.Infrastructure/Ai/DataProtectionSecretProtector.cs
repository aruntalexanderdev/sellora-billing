using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Sellora.Domain.Abstractions;

namespace Sellora.Infrastructure.Ai;

/// <summary>ASP.NET Data Protection implementation of <see cref="ISecretProtector"/>. The ring is stored in the database and protected outside it (D15).</summary>
public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    public const string Purpose = "Sellora.Ai.ProviderApiKey.v1";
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
}

/// <summary>Whether the Data Protection key ring is encrypted at rest outside the database (Key Vault or certificate). Registered by the host.</summary>
public sealed record AiKeyRingInfo(bool Protected);
