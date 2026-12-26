using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class TenanciesAndPrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "rent_month",
                table: "ledger_entries",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tenancy_id",
                table: "ledger_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "contact_email",
                table: "houses",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "contact_phone",
                table: "houses",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "latitude",
                table: "houses",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "longitude",
                table: "houses",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_guests",
                table: "houses",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "min_nights",
                table: "houses",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "time_zone",
                table: "houses",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "night_prices",
                columns: table => new
                {
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    night = table.Column<DateOnly>(type: "date", nullable: false),
                    price = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    min_nights = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_night_prices", x => new { x.house_id, x.night });
                    table.ForeignKey(
                        name: "fk_night_prices_houses_house_id",
                        column: x => x.house_id,
                        principalTable: "houses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tenancies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: true),
                    monthly_rent = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    deposit = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    rent_day = table.Column<int>(type: "integer", nullable: false),
                    notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenancies", x => x.id);
                    table.CheckConstraint("ck_tenancies_dates", "ends_on > starts_on");
                    table.ForeignKey(
                        name: "fk_tenancies_houses_house_id",
                        column: x => x.house_id,
                        principalTable: "houses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ledger_entries_tenancy_id_rent_month",
                table: "ledger_entries",
                columns: new[] { "tenancy_id", "rent_month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tenancies_house_id_starts_on",
                table: "tenancies",
                columns: new[] { "house_id", "starts_on" });

            migrationBuilder.AddForeignKey(
                name: "fk_ledger_entries_tenancies_tenancy_id",
                table: "ledger_entries",
                column: "tenancy_id",
                principalTable: "tenancies",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_ledger_entries_tenancies_tenancy_id",
                table: "ledger_entries");

            migrationBuilder.DropTable(
                name: "night_prices");

            migrationBuilder.DropTable(
                name: "tenancies");

            migrationBuilder.DropIndex(
                name: "ix_ledger_entries_tenancy_id_rent_month",
                table: "ledger_entries");

            migrationBuilder.DropColumn(
                name: "rent_month",
                table: "ledger_entries");

            migrationBuilder.DropColumn(
                name: "tenancy_id",
                table: "ledger_entries");

            migrationBuilder.DropColumn(
                name: "contact_email",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "contact_phone",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "latitude",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "longitude",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "max_guests",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "min_nights",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "time_zone",
                table: "houses");
        }
    }
}
