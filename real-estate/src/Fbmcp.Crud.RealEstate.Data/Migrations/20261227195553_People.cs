using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class People : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "code",
                table: "tenancies",
                type: "character varying(9)",
                maxLength: 9,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "person_id",
                table: "tenancies",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "tenant_email",
                table: "tenancies",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tenant_phone",
                table: "tenancies",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "code",
                table: "bookings",
                type: "character varying(9)",
                maxLength: 9,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "person_id",
                table: "bookings",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "people",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_people", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "person_marks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tenancy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person_marks", x => x.id);
                    table.CheckConstraint("ck_person_marks_stay", "num_nonnulls(booking_id, tenancy_id) = 1");
                    table.ForeignKey(
                        name: "fk_person_marks_bookings_booking_id",
                        column: x => x.booking_id,
                        principalTable: "bookings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_person_marks_people_person_id",
                        column: x => x.person_id,
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_person_marks_tenancies_tenancy_id",
                        column: x => x.tenancy_id,
                        principalTable: "tenancies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Each stay that is there becomes one person's. Who is the same person is suggested to the owner, not decided here.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION pg_temp.stay_code() RETURNS text LANGUAGE plpgsql VOLATILE AS $$
                DECLARE
                    letters constant text := '23456789BCDFGHJKMNPQRSTVWXZ';
                    random bytea := uuid_send(gen_random_uuid());
                    code text := '';
                BEGIN
                    -- Bytes 6 and 8 of a random uuid are partly fixed.
                    FOR i IN 1..8 LOOP
                        code := code || substr(letters, get_byte(random, (ARRAY[0,1,2,3,4,5,10,11])[i]) % 27 + 1, 1);
                    END LOOP;
                    RETURN substr(code, 1, 4) || '-' || substr(code, 5);
                END $$;

                CREATE FUNCTION pg_temp.name_mark(name text) RETURNS text LANGUAGE sql STABLE AS $$
                    SELECT left(string_agg(word, ' ' ORDER BY word COLLATE "C"), 254) FROM (
                        SELECT DISTINCT normalize(word, NFC) AS word
                        FROM regexp_split_to_table(lower(regexp_replace(normalize(name, NFD), U&'[\0300-\036F''\2019]', '', 'g')), '[^[:alnum:]]+') AS word
                        WHERE word <> '') w
                $$;

                UPDATE bookings SET person_id = id, code = pg_temp.stay_code();
                INSERT INTO people (id, owner_id, created_at)
                    SELECT s.id, h.owner_id, s.created_at FROM bookings s JOIN houses h ON h.id = s.house_id;
                INSERT INTO person_marks (id, owner_id, person_id, booking_id, kind, value)
                    SELECT gen_random_uuid(), h.owner_id, s.id, s.id, 'Name', pg_temp.name_mark(s.guest_name)
                    FROM bookings s JOIN houses h ON h.id = s.house_id WHERE pg_temp.name_mark(s.guest_name) IS NOT NULL;
                INSERT INTO person_marks (id, owner_id, person_id, booking_id, kind, value)
                    SELECT gen_random_uuid(), h.owner_id, s.id, s.id, 'Phone', '+' || p.digits
                    FROM bookings s JOIN houses h ON h.id = s.house_id
                    CROSS JOIN LATERAL (SELECT regexp_replace(regexp_replace(replace(s.guest_phone, '(0)', ''), '^\s*(\+|00)', ''), '[^0-9]', '', 'g') AS digits) p
                    WHERE s.guest_phone ~ '^\s*(\+|00)[0-9\s().\-/]+$' AND p.digits ~ '^[1-9][0-9]{7,14}$';

                UPDATE tenancies SET person_id = id, code = pg_temp.stay_code();
                INSERT INTO people (id, owner_id, created_at)
                    SELECT s.id, h.owner_id, s.created_at FROM tenancies s JOIN houses h ON h.id = s.house_id;
                INSERT INTO person_marks (id, owner_id, person_id, tenancy_id, kind, value)
                    SELECT gen_random_uuid(), h.owner_id, s.id, s.id, 'Name', pg_temp.name_mark(s.tenant_name)
                    FROM tenancies s JOIN houses h ON h.id = s.house_id WHERE pg_temp.name_mark(s.tenant_name) IS NOT NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_tenancies_code",
                table: "tenancies",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tenancies_person_id",
                table: "tenancies",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_code",
                table: "bookings",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bookings_person_id",
                table: "bookings",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_marks_booking_id",
                table: "person_marks",
                column: "booking_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_marks_owner_id_kind_value",
                table: "person_marks",
                columns: new[] { "owner_id", "kind", "value" });

            migrationBuilder.CreateIndex(
                name: "ix_person_marks_person_id",
                table: "person_marks",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_marks_tenancy_id",
                table: "person_marks",
                column: "tenancy_id");

            migrationBuilder.AddForeignKey(
                name: "fk_bookings_people_person_id",
                table: "bookings",
                column: "person_id",
                principalTable: "people",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_tenancies_people_person_id",
                table: "tenancies",
                column: "person_id",
                principalTable: "people",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_bookings_people_person_id",
                table: "bookings");

            migrationBuilder.DropForeignKey(
                name: "fk_tenancies_people_person_id",
                table: "tenancies");

            migrationBuilder.DropTable(
                name: "person_marks");

            migrationBuilder.DropTable(
                name: "people");

            migrationBuilder.DropIndex(
                name: "ix_tenancies_code",
                table: "tenancies");

            migrationBuilder.DropIndex(
                name: "ix_tenancies_person_id",
                table: "tenancies");

            migrationBuilder.DropIndex(
                name: "ix_bookings_code",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ix_bookings_person_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "code",
                table: "tenancies");

            migrationBuilder.DropColumn(
                name: "person_id",
                table: "tenancies");

            migrationBuilder.DropColumn(
                name: "tenant_email",
                table: "tenancies");

            migrationBuilder.DropColumn(
                name: "tenant_phone",
                table: "tenancies");

            migrationBuilder.DropColumn(
                name: "code",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "person_id",
                table: "bookings");
        }
    }
}
