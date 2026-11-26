using Microsoft.AspNetCore.Identity;

namespace Kemra.Api.Models;

/// <summary>
/// Admin account user. Identity owns the password, security stamp and lockout fields;
/// this schema slice adds no custom profile data and seeds no accounts.
/// </summary>
public sealed class ApplicationUser : IdentityUser<int>
{
}
