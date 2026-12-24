using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Template.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmailDeliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "MessagingNotificationDeliveries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClaimExpiresAtUtc",
                table: "MessagingNotificationDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClaimOwner",
                table: "MessagingNotificationDeliveries",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedAtUtc",
                table: "MessagingNotificationDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "MessagingNotificationDeliveries",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastFailureCode",
                table: "MessagingNotificationDeliveries",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextAttemptAtUtc",
                table: "MessagingNotificationDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MessagingNotificationDeliveries_NextAttemptAtUtc",
                table: "MessagingNotificationDeliveries",
                column: "NextAttemptAtUtc",
                filter: "\"NextAttemptAtUtc\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MessagingNotificationDeliveries_NextAttemptAtUtc",
                table: "MessagingNotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "MessagingNotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "ClaimExpiresAtUtc",
                table: "MessagingNotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "ClaimOwner",
                table: "MessagingNotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "CompletedAtUtc",
                table: "MessagingNotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "MessagingNotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "LastFailureCode",
                table: "MessagingNotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "NextAttemptAtUtc",
                table: "MessagingNotificationDeliveries");
        }
    }
}
