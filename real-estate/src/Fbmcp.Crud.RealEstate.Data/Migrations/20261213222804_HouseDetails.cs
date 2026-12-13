using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class HouseDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "bathrooms",
                table: "houses",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "city",
                table: "houses",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "country",
                table: "houses",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "neighbourhood",
                table: "houses",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "square_feet",
                table: "houses",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "year_built",
                table: "houses",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "bathrooms",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "city",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "country",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "neighbourhood",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "square_feet",
                table: "houses");

            migrationBuilder.DropColumn(
                name: "year_built",
                table: "houses");
        }
    }
}
