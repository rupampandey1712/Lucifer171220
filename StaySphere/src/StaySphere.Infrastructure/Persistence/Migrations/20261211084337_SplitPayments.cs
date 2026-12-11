using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StaySphere.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsReimbursement",
                schema: "payments",
                table: "Refunds",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SplitPayments",
                schema: "payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Total = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Currency = table.Column<string>(type: "nchar(3)", fixedLength: true, maxLength: 3, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SplitPayments", x => x.Id);
                    table.CheckConstraint("CK_SplitPayments_Total", "[Total] > 0");
                    table.ForeignKey(
                        name: "FK_SplitPayments_Payments_PaymentId",
                        column: x => x.PaymentId,
                        principalSchema: "payments",
                        principalTable: "Payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SplitPayments_Reservations_ReservationId",
                        column: x => x.ReservationId,
                        principalSchema: "booking",
                        principalTable: "Reservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SplitShares",
                schema: "payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SplitPaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    PayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AttemptId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AttemptStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ProviderPaymentId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CardLast4 = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    FailureReason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    PaidAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Reimbursed = table.Column<bool>(type: "bit", nullable: false),
                    RefundedAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SplitShares", x => x.Id);
                    table.CheckConstraint("CK_SplitShares_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_SplitShares_SplitPayments_SplitPaymentId",
                        column: x => x.SplitPaymentId,
                        principalSchema: "payments",
                        principalTable: "SplitPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SplitPayments_PaymentId",
                schema: "payments",
                table: "SplitPayments",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_SplitPayments_ReservationId",
                schema: "payments",
                table: "SplitPayments",
                column: "ReservationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SplitShares_AttemptId",
                schema: "payments",
                table: "SplitShares",
                column: "AttemptId",
                unique: true,
                filter: "[AttemptId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SplitShares_Email",
                schema: "payments",
                table: "SplitShares",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_SplitShares_SplitPaymentId",
                schema: "payments",
                table: "SplitShares",
                column: "SplitPaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_SplitShares_Status_AttemptStartedAt",
                schema: "payments",
                table: "SplitShares",
                columns: new[] { "Status", "AttemptStartedAt" },
                filter: "[Status] = 'Processing'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SplitShares",
                schema: "payments");

            migrationBuilder.DropTable(
                name: "SplitPayments",
                schema: "payments");

            migrationBuilder.DropColumn(
                name: "IsReimbursement",
                schema: "payments",
                table: "Refunds");
        }
    }
}
