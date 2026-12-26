using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.Monitoring.Data.Migrations
{
    /// <inheritdoc />
    public partial class AutoIncidentFingerprint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "alert_fingerprint",
                table: "incidents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "auto_created",
                table: "incidents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_incidents_workspace_slug_alert_fingerprint",
                table: "incidents",
                columns: new[] { "workspace_slug", "alert_fingerprint" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_incidents_workspace_slug_alert_fingerprint",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "alert_fingerprint",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "auto_created",
                table: "incidents");
        }
    }
}
