using System.Reflection;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the admin Identity schema slice. They inspect EF Core
/// model metadata and generated migration source only; no connection is opened.
/// </summary>
public static class IdentityModelChecks
{
    private static readonly string[] ExpectedIdentityTables =
    [
        "AspNetRoleClaims",
        "AspNetRoles",
        "AspNetUserClaims",
        "AspNetUserLogins",
        "AspNetUserRoles",
        "AspNetUserTokens",
        "AspNetUsers",
    ];

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;")
            .Options;

        using var context = new KemraDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;

        var user = model.FindEntityType(typeof(ApplicationUser))!;
        var role = model.FindEntityType(typeof(ApplicationRole))!;
        var roleClaim = model.FindEntityType(typeof(IdentityRoleClaim<int>))!;
        var userClaim = model.FindEntityType(typeof(IdentityUserClaim<int>))!;
        var userLogin = model.FindEntityType(typeof(IdentityUserLogin<int>))!;
        var userRole = model.FindEntityType(typeof(IdentityUserRole<int>))!;
        var userToken = model.FindEntityType(typeof(IdentityUserToken<int>))!;

        await checkAsync("KemraDbContext inherits IdentityDbContext with ApplicationUser and ApplicationRole", () =>
        {
            return Task.FromResult(
                typeof(KemraDbContext).BaseType == typeof(IdentityDbContext<ApplicationUser, ApplicationRole, int>));
        });

        await checkAsync("Identity schema version resolves to Version1 in the design-time model", () =>
        {
            // Identity uses Default (0.0) when no StoreOptions are registered; the EF model
            // maps both Default and Version1 to the Version1 table set.
            var version = GetSchemaVersion(context);
            return Task.FromResult(
                version == IdentitySchemaVersions.Default
                || version == IdentitySchemaVersions.Version1);
        });

        await checkAsync("Identity model has exactly the seven default AspNet tables", () =>
        {
            var identityTables = model.GetEntityTypes()
                .Select(entity => entity.GetTableName())
                .Where(name => name is not null && name.StartsWith("AspNet", StringComparison.Ordinal))
                .Select(name => name!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            return Task.FromResult(
                identityTables.SequenceEqual(ExpectedIdentityTables)
                && model.FindEntityType(typeof(IdentityUserPasskey<int>)) is null);
        });

        await checkAsync("Identity user and role use generated int keys and concurrency stamps", () =>
        {
            var userId = user.FindProperty("Id")!;
            var roleId = role.FindProperty("Id")!;
            var userStamp = user.FindProperty("ConcurrencyStamp")!;
            var roleStamp = role.FindProperty("ConcurrencyStamp")!;

            return Task.FromResult(
                HasKey(user, "Id")
                && HasKey(role, "Id")
                && userId.ClrType == typeof(int)
                && roleId.ClrType == typeof(int)
                && userId.ValueGenerated == ValueGenerated.OnAdd
                && roleId.ValueGenerated == ValueGenerated.OnAdd
                && userStamp.IsConcurrencyToken
                && roleStamp.IsConcurrencyToken);
        });

        await checkAsync("Identity normalized-name indexes have the expected names and uniqueness", () =>
        {
            return Task.FromResult(
                HasIndex(user, "UserNameIndex", ["NormalizedUserName"], unique: true, "[NormalizedUserName] IS NOT NULL")
                && HasIndex(user, "EmailIndex", ["NormalizedEmail"], unique: false)
                && HasIndex(role, "RoleNameIndex", ["NormalizedName"], unique: true, "[NormalizedName] IS NOT NULL"));
        });

        await checkAsync("Identity claim, login, role and token entities use default keys and indexes", () =>
        {
            return Task.FromResult(
                HasKey(userClaim, "Id")
                && HasKey(roleClaim, "Id")
                && HasKey(userRole, "UserId", "RoleId")
                && HasKey(userLogin, "LoginProvider", "ProviderKey")
                && HasKey(userToken, "UserId", "LoginProvider", "Name")
                && HasIndex(roleClaim, "IX_AspNetRoleClaims_RoleId", ["RoleId"], unique: false)
                && HasIndex(userClaim, "IX_AspNetUserClaims_UserId", ["UserId"], unique: false)
                && HasIndex(userLogin, "IX_AspNetUserLogins_UserId", ["UserId"], unique: false)
                && HasIndex(userRole, "IX_AspNetUserRoles_RoleId", ["RoleId"], unique: false));
        });

        await checkAsync("Identity FKs are required and cascade only inside the AspNet tables", () =>
        {
            // PH02 Batch 4 actor FKs on AspNetUsers are deliberately Restrict (checked separately
            // below); every remaining AspNet FK must still cascade inside the AspNet tables.
            string[] lifecycleActorProperties = ["CreatedByAdminUserId", "DisabledByAdminUserId", "EnabledByAdminUserId"];
            var cascadesStayInsideIdentity = model.GetEntityTypes()
                .Where(entity => entity.GetTableName() is { } name && name.StartsWith("AspNet", StringComparison.Ordinal))
                .SelectMany(entity => entity.GetForeignKeys())
                .Where(foreignKey => !(foreignKey.DeclaringEntityType == user
                    && foreignKey.Properties.Any(property => lifecycleActorProperties.Contains(property.Name))))
                .All(foreignKey => foreignKey.DeleteBehavior == DeleteBehavior.Cascade
                    && foreignKey.PrincipalEntityType.GetTableName() is { } principalTable
                    && principalTable.StartsWith("AspNet", StringComparison.Ordinal));

            return Task.FromResult(
                cascadesStayInsideIdentity
                && HasForeignKey(userClaim, user, ["UserId"], ["Id"])
                && HasForeignKey(roleClaim, role, ["RoleId"], ["Id"])
                && HasForeignKey(userRole, user, ["UserId"], ["Id"])
                && HasForeignKey(userRole, role, ["RoleId"], ["Id"])
                && HasForeignKey(userLogin, user, ["UserId"], ["Id"])
                && HasForeignKey(userToken, user, ["UserId"], ["Id"]));
        });

        await checkAsync("PH02-B4 lifecycle columns and self-referencing Restrict actor FKs exist without navigations", () =>
        {
            string[] actorProperties = ["CreatedByAdminUserId", "DisabledByAdminUserId", "EnabledByAdminUserId"];
            var isEnabled = user.FindProperty("IsEnabled");

            bool HasRestrictSelfForeignKey(string propertyName)
            {
                var foreignKey = user.GetForeignKeys().SingleOrDefault(candidate =>
                    candidate.Properties.Select(property => property.Name).SequenceEqual([propertyName]));
                return foreignKey is not null
                    && foreignKey.PrincipalEntityType == user
                    && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(["Id"])
                    && foreignKey.DeleteBehavior == DeleteBehavior.Restrict
                    && !foreignKey.IsRequired;
            }

            return Task.FromResult(
                isEnabled is not null
                && isEnabled.ClrType == typeof(bool)
                && !isEnabled.IsNullable
                && Equals(isEnabled.GetDefaultValue(), true)
                && actorProperties.All(propertyName =>
                    user.FindProperty(propertyName) is { } property
                    && property.ClrType == typeof(int?)
                    && property.IsNullable
                    && HasRestrictSelfForeignKey(propertyName))
                && !user.GetNavigations().Any(navigation =>
                    actorProperties.Any(propertyName =>
                        navigation.Name.Contains(propertyName.Replace("AdminUserId", string.Empty), StringComparison.Ordinal))));
        });

        await checkAsync("AddAdminIdentity migration has seven tables, movement references and no data or passkeys", () =>
        {
            var migrationsDirectory = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api", "Data", "Migrations"));

            var migrationPath = Directory.GetFiles(migrationsDirectory, "*_AddAdminIdentity.cs").SingleOrDefault();
            var snapshotPath = Path.Combine(migrationsDirectory, "KemraDbContextModelSnapshot.cs");
            if (migrationPath is null || !File.Exists(snapshotPath))
            {
                return Task.FromResult(false);
            }

            var migration = File.ReadAllText(migrationPath);
            var snapshot = File.ReadAllText(snapshotPath);

            string[] migrationTokens =
            [
                "name: \"AspNetRoles\"",
                "name: \"AspNetUsers\"",
                "name: \"AspNetRoleClaims\"",
                "name: \"AspNetUserClaims\"",
                "name: \"AspNetUserLogins\"",
                "name: \"AspNetUserRoles\"",
                "name: \"AspNetUserTokens\"",
                "name: \"OrderId\"",
                "name: \"UserId\"",
                "table: \"InventoryMovements\"",
                "name: \"IX_InventoryMovements_OrderId\"",
                "name: \"IX_InventoryMovements_UserId\"",
                "name: \"FK_InventoryMovements_Orders_OrderId\"",
                "name: \"FK_InventoryMovements_AspNetUsers_UserId\"",
                "onDelete: ReferentialAction.Restrict",
                "name: \"UserNameIndex\"",
                "name: \"EmailIndex\"",
                "name: \"RoleNameIndex\"",
            ];

            string[] snapshotTokens =
            [
                "Kemra.Api.Models.ApplicationUser",
                "Kemra.Api.Models.ApplicationRole",
                "Microsoft.AspNetCore.Identity.IdentityUserClaim<int>",
                "Microsoft.AspNetCore.Identity.IdentityUserRole<int>",
                "Microsoft.AspNetCore.Identity.IdentityUserLogin<int>",
                "Microsoft.AspNetCore.Identity.IdentityRoleClaim<int>",
                "Microsoft.AspNetCore.Identity.IdentityUserToken<int>",
                "b.ToTable(\"AspNetUsers\"",
                "b.ToTable(\"AspNetRoles\"",
                "b.ToTable(\"AspNetRoleClaims\"",
                "b.ToTable(\"AspNetUserClaims\"",
                "b.ToTable(\"AspNetUserLogins\"",
                "b.ToTable(\"AspNetUserRoles\"",
                "b.ToTable(\"AspNetUserTokens\"",
                "b.HasIndex(\"NormalizedUserName\")",
                "b.HasIndex(\"NormalizedEmail\")",
                "b.HasIndex(\"NormalizedName\")",
                "b.HasIndex(\"OrderId\")",
                "b.HasIndex(\"UserId\")",
            ];

            int restrictCount = migration.Split(
                "onDelete: ReferentialAction.Restrict", StringSplitOptions.None).Length - 1;

            return Task.FromResult(
                migrationTokens.All(token => migration.Contains(token, StringComparison.Ordinal))
                && snapshotTokens.All(token => snapshot.Contains(token, StringComparison.Ordinal))
                && restrictCount == 2
                && !migration.Contains("AspNetUserPasskeys", StringComparison.Ordinal)
                && !migration.Contains("InsertData", StringComparison.Ordinal)
                && !migration.Contains("UpdateData", StringComparison.Ordinal)
                && !migration.Contains("ActorUserId", StringComparison.Ordinal));
        });
    }

    private static Version? GetSchemaVersion(object context)
    {
        for (var type = context.GetType(); type is not null; type = type.BaseType)
        {
            var property = type.GetProperty(
                "SchemaVersion",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

            if (property?.GetValue(context) is Version version)
            {
                return version;
            }
        }

        return null;
    }

    private static bool HasKey(IEntityType entity, params string[] propertyNames) =>
        entity.FindPrimaryKey() is { } key
        && key.Properties.Select(property => property.Name).SequenceEqual(propertyNames);

    private static bool HasIndex(
        IEntityType entity,
        string databaseName,
        string[] propertyNames,
        bool unique,
        string? filter = null)
    {
        var index = entity.GetIndexes().SingleOrDefault(index =>
            index.GetDatabaseName() == databaseName
            && index.IsUnique == unique
            && index.Properties.Select(property => property.Name).SequenceEqual(propertyNames));

        return index is not null
            && index.FindAnnotation("Relational:Filter")?.Value as string == filter;
    }

    private static bool HasForeignKey(
        IEntityType entity,
        IEntityType principal,
        string[] dependentProperties,
        string[] principalProperties)
    {
        var foreignKey = entity.GetForeignKeys().SingleOrDefault(foreignKey =>
            foreignKey.PrincipalEntityType == principal
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(dependentProperties)
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(principalProperties));

        return foreignKey is not null
            && foreignKey.IsRequired
            && foreignKey.DeleteBehavior == DeleteBehavior.Cascade;
    }
}
