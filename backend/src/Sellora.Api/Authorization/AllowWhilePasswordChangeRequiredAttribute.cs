namespace Sellora.Api.Authorization;

/// <summary>
/// Marks an endpoint a user whose password was reset by an admin (<c>Users.MustChangePassword</c>) may still call
/// (forgot-password BR7, FP-D4): everything else answers 403 <c>password_change_required</c> from the company-context middleware.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowWhilePasswordChangeRequiredAttribute : Attribute;
