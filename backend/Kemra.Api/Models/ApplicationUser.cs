using Microsoft.AspNetCore.Identity;

namespace Kemra.Api.Models;

/// <summary>
/// Admin account user. Identity owns the password, security stamp and lockout fields.
/// PH02 Batch 4 adds the account-lifecycle fields prescribed by the target data model
/// (Batch 9): <see cref="IsEnabled"/> plus created/disabled/enabled actor audit fields.
/// Persisted by migration #15 (AddAdminAccountLifecycle): <c>IsEnabled</c> defaults
/// to true and the actor fields are self-referencing Restrict foreign keys.
/// </summary>
public sealed class ApplicationUser : IdentityUser<int>
{
    /// <summary>False disables the account immediately (login and live sessions rejected).</summary>
    public bool IsEnabled { get; set; } = true;

    public int? CreatedByAdminUserId { get; set; }

    public int? DisabledByAdminUserId { get; set; }

    public DateTimeOffset? DisabledAt { get; set; }

    public int? EnabledByAdminUserId { get; set; }

    public DateTimeOffset? EnabledAt { get; set; }
}
