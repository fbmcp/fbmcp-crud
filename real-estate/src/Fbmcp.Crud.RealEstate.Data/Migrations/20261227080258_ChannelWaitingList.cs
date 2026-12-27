using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChannelWaitingList : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "full_on",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "last_checked_at",
                table: "channel_links");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "prices_blocked_until",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "accounts_next_at",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "accounts_until",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "bookings_asked_at",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "claimed_until",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "next_full_at",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<List<DateTimeOffset>>(
                name: "night_calls",
                table: "channel_links",
                type: "timestamp with time zone[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "nights_blocked_until",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<List<DateTimeOffset>>(
                name: "price_calls",
                table: "channel_links",
                type: "timestamp with time zone[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<bool>(
                name: "needs_reading",
                table: "channel_changes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "routine",
                table: "channel_changes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "seen_at",
                table: "channel_accounts",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.CreateTable(
                name: "channel_budgets",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    free = table.Column<double>(type: "double precision", nullable: false),
                    counted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    failures = table.Column<int>(type: "integer", nullable: false),
                    paused_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_budgets", x => x.name);
                });

            migrationBuilder.CreateTable(
                name: "channel_progress",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    read_up_to = table.Column<long>(type: "bigint", nullable: false),
                    read_pages = table.Column<int>(type: "integer", nullable: false),
                    read_failures = table.Column<int>(type: "integer", nullable: false),
                    read_retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    bookings_asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    accounts_next_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    requests_next_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    requests_full_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    requests_read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_progress", x => x.id);
                });

            migrationBuilder.InsertData(
                table: "channel_progress",
                columns: new[] { "id", "accounts_next_at", "bookings_asked_at", "opened_at", "read_at", "read_failures", "read_pages", "read_retry_at", "read_up_to", "requests_full_at", "requests_next_at", "requests_read_at" },
                values: new object[] { 1, null, null, null, null, 0, 0, null, 0L, null, null, null });

            migrationBuilder.CreateIndex(
                name: "ix_channel_links_accounts_next_at",
                table: "channel_links",
                column: "accounts_next_at",
                filter: "accounts_next_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_channel_links_bookings_asked_at",
                table: "channel_links",
                column: "bookings_asked_at",
                filter: "bookings_asked_at IS NOT NULL");

            // Each house gets its own time of the day for the daily repeat.
            migrationBuilder.Sql("UPDATE channel_links SET next_full_at = now() + random() * interval '24 hours'");

            migrationBuilder.CreateIndex(
                name: "ix_channel_links_next_full_at",
                table: "channel_links",
                column: "next_full_at");

            migrationBuilder.CreateIndex(
                name: "ix_channel_changes_routine_kind_id",
                table: "channel_changes",
                columns: new[] { "routine", "kind", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_budgets");

            migrationBuilder.DropTable(
                name: "channel_progress");

            migrationBuilder.DropIndex(
                name: "ix_channel_links_accounts_next_at",
                table: "channel_links");

            migrationBuilder.DropIndex(
                name: "ix_channel_links_bookings_asked_at",
                table: "channel_links");

            migrationBuilder.DropIndex(
                name: "ix_channel_links_next_full_at",
                table: "channel_links");

            migrationBuilder.DropIndex(
                name: "ix_channel_changes_routine_kind_id",
                table: "channel_changes");

            migrationBuilder.DropColumn(
                name: "accounts_next_at",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "accounts_until",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "bookings_asked_at",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "claimed_until",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "next_full_at",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "night_calls",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "nights_blocked_until",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "price_calls",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "needs_reading",
                table: "channel_changes");

            migrationBuilder.DropColumn(
                name: "routine",
                table: "channel_changes");

            migrationBuilder.DropColumn(
                name: "seen_at",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "prices_blocked_until",
                table: "channel_links");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_checked_at",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "full_on",
                table: "channel_links",
                type: "date",
                nullable: true);
        }
    }
}
