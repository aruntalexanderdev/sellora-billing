using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>AI-assist audit marker (D7): records that a saved <c>reason</c>/<c>notes</c> value came from an accepted AI suggestion.
/// Rows carry the field, mode and language only - never the text. Written in the save's own transaction, on the fresh path only.
/// Accepting the marker needs neither <c>Ai.Assist</c> nor the company switch (G-API6).</summary>
internal static class AiAssistAudit
{
    public const string Reason = "reason";
    public const string Notes = "notes";
    public const string Message = "message";
    public const string Title = "title"; // D17: announcement title
    public const string Description = "description";
    public const string HeaderLines = "headerLines";
    public const string FooterText = "footerText";
    public const string TermsText = "termsText";

    private static readonly string[] Languages = ["en", "ml", "ml-Latn"];

    /// <summary>Run before any write. Rejects unknown/duplicate fields, more entries than the method has allowed fields and unsupported languages.</summary>
    public static void Validate(IReadOnlyList<AiAssistedField>? fields, params string[] allowedFieldNames)
    {
        if (fields is null || fields.Count == 0) return;
        if (fields.Count > allowedFieldNames.Length)
            throw new DomainValidationException("aiAssistedFields", $"At most {allowedFieldNames.Length} AI-assisted fields can be declared.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in fields)
        {
            if (f is null || !allowedFieldNames.Contains(f.Field, StringComparer.Ordinal))
                throw new DomainValidationException("aiAssistedFields", $"'{f?.Field}' is not an AI-assistable field here.");
            if (!seen.Add(f.Field))
                throw new DomainValidationException("aiAssistedFields", $"The field '{f.Field}' is declared more than once.");
            if (!Enum.IsDefined(f.Mode))
                throw new DomainValidationException("aiAssistedFields", "The AI-assist mode is not recognised.");
            if (f.Language is not null && !Languages.Contains(f.Language, StringComparer.Ordinal))
                throw new DomainValidationException("aiAssistedFields", "The language must be one of en, ml, ml-Latn.");
        }
    }

    /// <summary>One <c>ai.assist_accepted</c> event per declared field whose saved value is not blank. Call before SaveChanges.</summary>
    /// <param name="savedValue">Returns the value that was saved for a field name ("reason"/"notes").</param>
    public static void Append(
        SelloraDbContext db, Guid userId, string? correlationId, IReadOnlyList<AiAssistedField>? fields,
        string targetType, Guid targetId, Func<string, string?> savedValue)
    {
        if (fields is null) return;
        foreach (var f in fields)
        {
            if (string.IsNullOrWhiteSpace(savedValue(f.Field))) continue;
            AuditLog.Append(db, userId, correlationId, AuditActions.AiAssistAccepted, targetType, targetId, null, null,
                new { field = f.Field, mode = f.Mode.ToString(), language = f.Language });
        }
    }
}
