using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kemra.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExpandBannersForHeroContent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Banners_Destination_ExactlyOne",
                table: "Banners");

            migrationBuilder.AlterColumn<string>(
                name: "Title",
                table: "Banners",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(256)",
                oldMaxLength: 256);

            migrationBuilder.AlterColumn<string>(
                name: "CtaLabel",
                table: "Banners",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(64)",
                oldMaxLength: 64);

            migrationBuilder.AddColumn<string>(
                name: "Eyebrow",
                table: "Banners",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CtaLink",
                table: "Banners",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AltText",
                table: "Banners",
                type: "nvarchar(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowEyebrow",
                table: "Banners",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowTitle",
                table: "Banners",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowDescription",
                table: "Banners",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowButton",
                table: "Banners",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "ContentAlignment",
                table: "Banners",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "left");

            migrationBuilder.AddColumn<int>(
                name: "OverlayOpacity",
                table: "Banners",
                type: "int",
                nullable: false,
                defaultValue: 48);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartsAt",
                table: "Banners",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EndsAt",
                table: "Banners",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Banners",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CreatedAt",
                table: "Banners",
                type: "datetimeoffset",
                nullable: false,
                defaultValueSql: "SYSUTCDATETIME()");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAt",
                table: "Banners",
                type: "datetimeoffset",
                nullable: false,
                defaultValueSql: "SYSUTCDATETIME()");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Banners_Destination_NotBoth",
                table: "Banners",
                sql: "[CategoryId] IS NULL OR [CollectionId] IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Banners_ContentAlignment",
                table: "Banners",
                sql: "[ContentAlignment] IN ('left', 'center', 'right')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Banners_OverlayOpacity",
                table: "Banners",
                sql: "[OverlayOpacity] BETWEEN 0 AND 100");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Banners_Schedule_Window",
                table: "Banners",
                sql: "[EndsAt] IS NULL OR [StartsAt] IS NULL OR [EndsAt] >= [StartsAt]");

            migrationBuilder.CreateIndex(
                name: "IX_Banners_Visibility_Window",
                table: "Banners",
                columns: new[] { "IsVisible", "StartsAt", "EndsAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Banners_Visibility_Window",
                table: "Banners");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Banners_Destination_NotBoth",
                table: "Banners");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Banners_ContentAlignment",
                table: "Banners");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Banners_OverlayOpacity",
                table: "Banners");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Banners_Schedule_Window",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "Eyebrow",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "CtaLink",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "AltText",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "ShowEyebrow",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "ShowTitle",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "ShowDescription",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "ShowButton",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "ContentAlignment",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "OverlayOpacity",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "StartsAt",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "EndsAt",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "Banners");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "Banners");

            migrationBuilder.AlterColumn<string>(
                name: "Title",
                table: "Banners",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(256)",
                oldMaxLength: 256,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "CtaLabel",
                table: "Banners",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Banners_Destination_ExactlyOne",
                table: "Banners",
                sql: "([CategoryId] IS NOT NULL AND [CollectionId] IS NULL) OR ([CategoryId] IS NULL AND [CollectionId] IS NOT NULL)");
        }
    }
}
