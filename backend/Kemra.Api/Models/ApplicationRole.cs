using Microsoft.AspNetCore.Identity;

namespace Kemra.Api.Models;

/// <summary>
/// Admin role. The default Identity claim and user-role entities are used unchanged;
/// this schema slice seeds no roles.
/// </summary>
public sealed class ApplicationRole : IdentityRole<int>
{
}
