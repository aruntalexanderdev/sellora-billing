namespace Sellora.Domain.Abstractions;

/// <summary>What a forgot-password request did. Never returned to the caller (BR1): the endpoint always answers the same.</summary>
public enum PasswordResetRequestOutcome
{
    /// <summary>An open "password reset requested" action was raised for the company's reset-permission holders.</summary>
    Requested,
    /// <summary>An open request for this user already exists (BR4).</summary>
    AlreadyOpen,
    /// <summary>No active user with that email.</summary>
    UnknownOrInactive,
    /// <summary>The user is an active member of no company or of more than one (FP-D2).</summary>
    NotSingleCompany,
}

/// <summary>Forgot-password step 1: turns an anonymous request into an admin action notification (docs/features/forgot-password.md).</summary>
public interface IPasswordResetRequestService
{
    Task<PasswordResetRequestOutcome> RequestAsync(string email, CancellationToken ct = default);
}
