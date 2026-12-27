using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class GuestReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "review_topic",
                table: "maintenance_tasks",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviews_full_at",
                table: "channel_progress",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviews_next_at",
                table: "channel_progress",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviews_read_at",
                table: "channel_progress",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviews_next_at",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "reviews_on",
                table: "channel_links",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "reviews",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: true),
                    platform = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    guest_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    text = table.Column<string>(type: "text", nullable: true),
                    text_version = table.Column<int>(type: "integer", nullable: false),
                    score = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: true),
                    scores = table.Column<string>(type: "jsonb", nullable: false),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    hidden = table.Column<bool>(type: "boolean", nullable: false),
                    replied = table.Column<bool>(type: "boolean", nullable: false),
                    written_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    answer_by = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sorted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sorted_by_owner = table.Column<bool>(type: "boolean", nullable: false),
                    language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    urgent = table.Column<bool>(type: "boolean", nullable: false),
                    urgent_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    english = table.Column<string>(type: "text", nullable: true),
                    reply_state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reply = table.Column<string>(type: "text", nullable: true),
                    reply_english = table.Column<string>(type: "text", nullable: true),
                    reply_edited = table.Column<bool>(type: "boolean", nullable: false),
                    reply_outdated = table.Column<bool>(type: "boolean", nullable: false),
                    reply_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reply_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reply_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    claimed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reviews", x => x.id);
                    table.ForeignKey(
                        name: "fk_reviews_bookings_booking_id",
                        column: x => x.booking_id,
                        principalTable: "bookings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_reviews_houses_house_id",
                        column: x => x.house_id,
                        principalTable: "houses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "review_mentions",
                columns: table => new
                {
                    review_id = table.Column<string>(type: "character varying(64)", nullable: false),
                    topic = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    good = table.Column<bool>(type: "boolean", nullable: false),
                    quote = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_mentions", x => new { x.review_id, x.topic, x.good });
                    table.ForeignKey(
                        name: "fk_review_mentions_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "channel_progress",
                keyColumn: "id",
                keyValue: 1,
                columns: new[] { "reviews_full_at", "reviews_next_at", "reviews_read_at" },
                values: new object[] { null, null, null });

            migrationBuilder.CreateIndex(
                name: "ix_reviews_booking_id",
                table: "reviews",
                column: "booking_id");

            migrationBuilder.CreateIndex(
                name: "ix_reviews_house_id_written_at",
                table: "reviews",
                columns: new[] { "house_id", "written_at" });

            migrationBuilder.CreateIndex(
                name: "ix_reviews_to_answer",
                table: "reviews",
                column: "reply_state",
                filter: "reply_state = 'Ready' OR (reply_state = 'None' AND NOT replied AND text IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_reviews_to_sort",
                table: "reviews",
                column: "written_at",
                filter: "sorted_at IS NULL AND text IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "review_mentions");

            migrationBuilder.DropTable(
                name: "reviews");

            migrationBuilder.DropColumn(
                name: "review_topic",
                table: "maintenance_tasks");

            migrationBuilder.DropColumn(
                name: "reviews_full_at",
                table: "channel_progress");

            migrationBuilder.DropColumn(
                name: "reviews_next_at",
                table: "channel_progress");

            migrationBuilder.DropColumn(
                name: "reviews_read_at",
                table: "channel_progress");

            migrationBuilder.DropColumn(
                name: "reviews_next_at",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "reviews_on",
                table: "channel_links");
        }
    }
}
