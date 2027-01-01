using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class GuestMessages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "messages_next_at",
                table: "channel_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "message_threads",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_external_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    seen = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    taken_version = table.Column<long>(type: "bigint", nullable: false),
                    gone = table.Column<bool>(type: "boolean", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_message_threads", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_links_messages_next_at",
                table: "channel_links",
                column: "messages_next_at");

            migrationBuilder.CreateIndex(
                name: "ix_message_threads_booking_external_id",
                table: "message_threads",
                column: "booking_external_id");

            migrationBuilder.CreateIndex(
                name: "ix_message_threads_house_id",
                table: "message_threads",
                column: "house_id");

            migrationBuilder.CreateIndex(
                name: "ix_message_threads_news",
                table: "message_threads",
                column: "retry_at",
                filter: "version > taken_version");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "message_threads");

            migrationBuilder.DropIndex(
                name: "ix_channel_links_messages_next_at",
                table: "channel_links");

            migrationBuilder.DropColumn(
                name: "messages_next_at",
                table: "channel_links");
        }
    }
}
