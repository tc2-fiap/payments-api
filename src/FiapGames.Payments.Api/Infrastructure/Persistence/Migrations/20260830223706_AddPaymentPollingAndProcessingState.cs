using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FiapGames.Payments.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentPollingAndProcessingState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalReference",
                schema: "payments",
                table: "payments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextPollAtUtc",
                schema: "payments",
                table: "payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PollAttempts",
                schema: "payments",
                table: "payments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_payments_Status_NextPollAtUtc",
                schema: "payments",
                table: "payments",
                columns: new[] { "Status", "NextPollAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_payments_Status_NextPollAtUtc",
                schema: "payments",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "ExternalReference",
                schema: "payments",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "NextPollAtUtc",
                schema: "payments",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "PollAttempts",
                schema: "payments",
                table: "payments");
        }
    }
}
