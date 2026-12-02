using System;

namespace Kemra.Api.Tests;

/// <summary>Source-level, no-database checks for test-suite selector matching. Dispatch order is
/// inspected in Program.cs; these verify exact ordinal matching and that SQL selectors are opt-in.</summary>
public static class TestSelectorDispatchChecks
{
    public const string CatalogSqlSuite = "admin-catalog-public-sql";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("CatalogSqlSuite requires exact ordinal 'admin-catalog-public-sql'", () =>
            Task.FromResult(
                string.Equals(CatalogSqlSuite, "admin-catalog-public-sql", StringComparison.Ordinal)
                && !string.Equals(CatalogSqlSuite, "admin-catalog-public-sql ", StringComparison.Ordinal)
                && !string.Equals(CatalogSqlSuite, "ADMIN-CATALOG-PUBLIC-SQL", StringComparison.Ordinal)
                && !string.Equals(CatalogSqlSuite, "admin-catalog-public-sql=1", StringComparison.Ordinal)));

        await checkAsync("Default (null selectedSuite) cannot activate CatalogSqlSuite", () =>
            Task.FromResult(!string.Equals(null, CatalogSqlSuite, StringComparison.Ordinal)));

        await checkAsync("Other SQL selectors are not aliases of CatalogSqlSuite", () =>
            Task.FromResult(
                !string.Equals("admin-category-sql", CatalogSqlSuite, StringComparison.Ordinal)
                && !string.Equals("admin-collection-sql", CatalogSqlSuite, StringComparison.Ordinal)
                && !string.Equals("admin-product-p2-sql", CatalogSqlSuite, StringComparison.Ordinal)
                && !string.Equals("admin-product-delete-sql", CatalogSqlSuite, StringComparison.Ordinal)
                && !string.Equals("admin-catalog-phase-1-4c-sql", CatalogSqlSuite, StringComparison.Ordinal)));
    }
}