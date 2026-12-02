using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kemra.Api.Data.Migrations;

/// <inheritdoc />
public partial class AddCategoryAndProductIntegrityChecks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddCheckConstraint(
            name: "CK_Categories_ParentId_NotSelf",
            table: "Categories",
            sql: "[ParentId] IS NULL OR [ParentId] <> [Id]");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Products_PublicationStatus",
            table: "Products",
            sql: "[PublicationStatus] IN ('draft', 'published', 'archived')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Products_PublicationStatus",
            table: "Products");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Categories_ParentId_NotSelf",
            table: "Categories");
    }
}
