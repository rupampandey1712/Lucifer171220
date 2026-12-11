using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StaySphere.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FraudScamDetection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AddedAt",
                schema: "catalog",
                table: "PropertyImages",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Fingerprint",
                schema: "catalog",
                table: "PropertyImages",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Safety",
                schema: "engagement",
                table: "Messages",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Outcome",
                schema: "trust",
                table: "FraudChecks",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Pending");

            // Alerts acknowledged before review outcomes existed count as confirmed.
            migrationBuilder.Sql("UPDATE [trust].[FraudChecks] SET [Outcome] = 'Confirmed' WHERE [Acknowledged] = 1;");

            migrationBuilder.AddColumn<string>(
                name: "ResolutionNote",
                schema: "trust",
                table: "FraudChecks",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResolvedAt",
                schema: "trust",
                table: "FraudChecks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ResolvedById",
                schema: "trust",
                table: "FraudChecks",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Messages_SenderId_SentAt",
                schema: "engagement",
                table: "Messages",
                columns: new[] { "SenderId", "SentAt" },
                filter: "[Safety] <> 0");

            migrationBuilder.CreateIndex(
                name: "IX_FraudChecks_Acknowledged_Score_CreatedAt",
                schema: "trust",
                table: "FraudChecks",
                columns: new[] { "Acknowledged", "Score", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FraudChecks_UserId_RuleCode_CreatedAt",
                schema: "trust",
                table: "FraudChecks",
                columns: new[] { "UserId", "RuleCode", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Messages_SenderId_SentAt",
                schema: "engagement",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_FraudChecks_Acknowledged_Score_CreatedAt",
                schema: "trust",
                table: "FraudChecks");

            migrationBuilder.DropIndex(
                name: "IX_FraudChecks_UserId_RuleCode_CreatedAt",
                schema: "trust",
                table: "FraudChecks");

            migrationBuilder.DropColumn(
                name: "AddedAt",
                schema: "catalog",
                table: "PropertyImages");

            migrationBuilder.DropColumn(
                name: "Fingerprint",
                schema: "catalog",
                table: "PropertyImages");

            migrationBuilder.DropColumn(
                name: "Safety",
                schema: "engagement",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "Outcome",
                schema: "trust",
                table: "FraudChecks");

            migrationBuilder.DropColumn(
                name: "ResolutionNote",
                schema: "trust",
                table: "FraudChecks");

            migrationBuilder.DropColumn(
                name: "ResolvedAt",
                schema: "trust",
                table: "FraudChecks");

            migrationBuilder.DropColumn(
                name: "ResolvedById",
                schema: "trust",
                table: "FraudChecks");
        }
    }
}
