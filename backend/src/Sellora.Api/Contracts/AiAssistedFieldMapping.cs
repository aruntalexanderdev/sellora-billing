using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;

namespace Sellora.Api.Contracts;

/// <summary>Maps the optional <c>aiAssistedFields</c> audit marker of a save request onto the domain input (null stays null).</summary>
public static class AiAssistedFieldMapping
{
    public static IReadOnlyList<AiAssistedField>? ToDomain(this IReadOnlyList<AiAssistedFieldRequest>? fields) =>
        fields?.Select(f => f is null || f.Mode is null
            ? throw new DomainValidationException("aiAssistedFields", "Each AI-assisted field needs a field name and a mode.")
            : new AiAssistedField(f.Field, f.Mode.Value, f.Language)).ToList();
}
