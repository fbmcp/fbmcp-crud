using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChannelSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "currency",
                table: "bookings",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_id",
                table: "bookings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "guest_email",
                table: "bookings",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "guest_phone",
                table: "bookings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "platform_notes",
                table: "bookings",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reservation_code",
                table: "bookings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "revision_at",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "revision_id",
                table: "bookings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source",
                table: "bookings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_changes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    from = table.Column<DateOnly>(type: "date", nullable: false),
                    to = table.Column<DateOnly>(type: "date", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_changes", x => x.id);
                    table.CheckConstraint("ck_channel_changes_nights", "\"to\" > \"from\"");
                    table.ForeignKey(
                        name: "fk_channel_changes_houses_house_id",
                        column: x => x.house_id,
                        principalTable: "houses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "channel_links",
                columns: table => new
                {
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    property_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    room_type_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    rate_plan_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    details_changed = table.Column<bool>(type: "boolean", nullable: false),
                    live_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    full_on = table.Column<DateOnly>(type: "date", nullable: true),
                    last_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    send_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    receive_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_links", x => x.house_id);
                    table.ForeignKey(
                        name: "fk_channel_links_houses_house_id",
                        column: x => x.house_id,
                        principalTable: "houses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_external_id",
                table: "bookings",
                column: "external_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_changes_house_id_kind",
                table: "channel_changes",
                columns: new[] { "house_id", "kind" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_links_property_id",
                table: "channel_links",
                column: "property_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_changes");

            migrationBuilder.DropTable(
                name: "channel_links");

            migrationBuilder.DropIndex(
                name: "ix_bookings_external_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "currency",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "external_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "guest_email",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "guest_phone",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "platform_notes",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "reservation_code",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "revision_at",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "revision_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "source",
                table: "bookings");
        }
    }
}
