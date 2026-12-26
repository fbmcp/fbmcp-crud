using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class HousePlaceAndCurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Until now every house was in pounds and square feet.
            migrationBuilder.AddColumn<string>(
                name: "currency",
                table: "houses",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "GBP");

            migrationBuilder.AddColumn<decimal>(
                name: "current_value",
                table: "houses",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "place_id",
                table: "houses",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "size_unit",
                table: "houses",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "SquareFeet");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "currency",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "current_value",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "place_id",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "size_unit",
                table: "houses");
        }
    }
}
