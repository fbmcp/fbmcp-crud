// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <inheritdoc />
    public partial class Leaving : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "tenant_name",
                table: "tenancies",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "forgotten_at",
                table: "tenancies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "forgotten",
                table: "reviews",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "forgotten_at",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_leftovers",
                columns: table => new
                {
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_leftovers", x => new { x.kind, x.external_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_tenancies_known_tenants",
                table: "tenancies",
                column: "ends_on",
                filter: "forgotten_at IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_tenancies_tenant",
                table: "tenancies",
                sql: "tenant_name IS NOT NULL OR forgotten_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_known_guests",
                table: "bookings",
                column: "check_out",
                filter: "forgotten_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_channel_leftovers_owner_id",
                table: "channel_leftovers",
                column: "owner_id");

            migrationBuilder.Sql(
                """
                -- Once the person was deleted out of a stay, nothing about one gets in again, whoever saves the row.
                CREATE FUNCTION stay_without_person() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
                BEGIN
                    NEW.forgotten_at := COALESCE(OLD.forgotten_at, NEW.forgotten_at);
                    NEW.notes := NULL;
                    IF TG_TABLE_NAME = 'bookings' THEN
                        NEW.guest_name := NULL; NEW.guest_email := NULL; NEW.guest_phone := NULL;
                        NEW.reservation_code := NULL; NEW.platform_notes := NULL;
                    ELSE
                        NEW.tenant_name := NULL; NEW.tenant_email := NULL; NEW.tenant_phone := NULL;
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER forgotten BEFORE UPDATE ON bookings FOR EACH ROW
                    WHEN (OLD.forgotten_at IS NOT NULL OR NEW.forgotten_at IS NOT NULL) EXECUTE FUNCTION stay_without_person();
                CREATE TRIGGER forgotten BEFORE UPDATE ON tenancies FOR EACH ROW
                    WHEN (OLD.forgotten_at IS NOT NULL OR NEW.forgotten_at IS NOT NULL) EXECUTE FUNCTION stay_without_person();

                -- The same for a review, also for one that arrives after its guest was deleted. Only the score stays.
                CREATE FUNCTION review_without_person() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        NEW.forgotten := NEW.forgotten OR OLD.forgotten;
                    END IF;
                    IF NOT NEW.forgotten AND NEW.booking_id IS NOT NULL THEN
                        NEW.forgotten := EXISTS (SELECT 1 FROM bookings b WHERE b.id = NEW.booking_id AND b.forgotten_at IS NOT NULL);
                    END IF;
                    IF NEW.forgotten THEN
                        NEW.guest_name := NULL; NEW.text := NULL; NEW.english := NULL;
                        NEW.reply := NULL; NEW.reply_english := NULL; NEW.reply_error := NULL;
                        NEW.reply_state := CASE WHEN NEW.reply_state = 'Posted' THEN 'Posted' ELSE 'None' END;
                        NEW.urgent := false;
                        UPDATE review_mentions SET quote = NULL WHERE review_id = NEW.id AND quote IS NOT NULL;
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER forgotten BEFORE INSERT OR UPDATE ON reviews FOR EACH ROW EXECUTE FUNCTION review_without_person();

                -- What stays at the channel manager when a house goes. An account that also sells another house is kept.
                CREATE FUNCTION leave_channel_manager() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                BEGIN
                    INSERT INTO channel_leftovers (kind, external_id, owner_id, attempts)
                    SELECT 'Account', a.external_id, OLD.owner_id, 0 FROM channel_accounts a
                    WHERE a.house_id = OLD.id AND NOT EXISTS (SELECT 1 FROM channel_accounts o WHERE o.external_id = a.external_id AND o.house_id <> OLD.id)
                    UNION ALL
                    SELECT 'Property', l.property_id, OLD.owner_id, 0 FROM channel_links l WHERE l.house_id = OLD.id AND l.property_id IS NOT NULL
                    ON CONFLICT DO NOTHING;
                    RETURN OLD;
                END $$;
                CREATE TRIGGER leave_channel_manager BEFORE DELETE ON houses FOR EACH ROW EXECUTE FUNCTION leave_channel_manager();

                -- Everything of a person who deletes their account: what is theirs, and their name on what they did for others.
                -- False, and nothing is done, while a booking platform can still sell one of their houses.
                CREATE FUNCTION forget_person(person text) RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                BEGIN
                    PERFORM 1 FROM houses h WHERE h.owner_id = person ORDER BY h.id FOR UPDATE;
                    PERFORM pg_advisory_xact_lock(hashtextextended(person, 1));
                    IF EXISTS (SELECT 1 FROM channel_links l WHERE l.owner_id = person
                               AND (l.state = 'Open' OR EXISTS (SELECT 1 FROM channel_changes c WHERE c.house_id = l.house_id))) THEN
                        RETURN false;
                    END IF;
                    INSERT INTO channel_leftovers (kind, external_id, owner_id, attempts)
                    SELECT DISTINCT 'Account', a.external_id, person, 0 FROM channel_accounts a WHERE a.owner_id = person
                    UNION ALL
                    SELECT 'Group', g.group_id, person, 0 FROM channel_owners g WHERE g.owner_id = person
                    ON CONFLICT DO NOTHING;
                    DELETE FROM channel_owners WHERE owner_id = person;
                    UPDATE message_threads SET gone = true, booking_external_id = NULL, seen = NULL, version = version + 1, retry_at = NULL
                    WHERE owner_id = person AND NOT gone;
                    DELETE FROM houses WHERE owner_id = person;
                    UPDATE message_threads SET owner_id = NULL WHERE owner_id = person;
                    DELETE FROM people WHERE owner_id = person;
                    DELETE FROM invitations WHERE owner_id = person;
                    DELETE FROM team_people WHERE owner_id = person OR user_id = person;
                    DELETE FROM notices WHERE user_id = person;
                    DELETE FROM code_views WHERE user_id = person;
                    UPDATE cleanings SET done_by = 'deleted' WHERE done_by = person;
                    UPDATE task_notes SET author_id = 'deleted' WHERE author_id = person;
                    UPDATE maintenance_tasks SET created_by = 'deleted' WHERE created_by = person;
                    UPDATE reviews SET reply_by = 'deleted' WHERE reply_by = person;
                    DELETE FROM owner_keys WHERE owner_id = person;
                    RETURN true;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION forget_person(text); DROP FUNCTION leave_channel_manager() CASCADE; DROP FUNCTION review_without_person() CASCADE; DROP FUNCTION stay_without_person() CASCADE;");

            migrationBuilder.DropTable(
                name: "channel_leftovers");

            migrationBuilder.DropIndex(
                name: "ix_tenancies_known_tenants",
                table: "tenancies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_tenancies_tenant",
                table: "tenancies");

            migrationBuilder.DropIndex(
                name: "ix_bookings_known_guests",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "forgotten_at",
                table: "tenancies");

            migrationBuilder.DropColumn(
                name: "forgotten",
                table: "reviews");

            migrationBuilder.DropColumn(
                name: "forgotten_at",
                table: "bookings");

            migrationBuilder.AlterColumn<string>(
                name: "tenant_name",
                table: "tenancies",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
