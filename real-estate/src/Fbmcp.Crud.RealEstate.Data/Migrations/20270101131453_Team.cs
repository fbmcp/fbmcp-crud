// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <summary>
    /// The people who help an owner, with the houses and the rights of each, the codes of doors, and the cleanings. The
    /// database itself notes each look at a code, and asks for a new plan of a house's cleanings when its stays change.
    /// </summary>
    public partial class Team : Migration
    {
        private static readonly string[] OfHouses =
            ["house_members", "invitation_houses", "house_codes", "code_views", "cleanings", "notices", "cleaning_wishes", "task_notes"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "created_by",
                table: "maintenance_tasks",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "follow_up",
                table: "maintenance_tasks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "cleaning_wishes",
                columns: table => new
                {
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quiet = table.Column<bool>(type: "boolean", nullable: false),
                    asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cleaning_wishes", x => x.house_id);
                });

            migrationBuilder.CreateTable(
                name: "cleanings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stay_id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrives_on = table.Column<DateOnly>(type: "date", nullable: false),
                    leaves_on = table.Column<DateOnly>(type: "date", nullable: false),
                    next_arrival = table.Column<DateOnly>(type: "date", nullable: true),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    done_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reminded_for = table.Column<DateOnly>(type: "date", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cleanings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "house_codes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_house_codes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "house_members",
                columns: table => new
                {
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sees_contacts = table.Column<bool>(type: "boolean", nullable: false),
                    sees_codes = table.Column<bool>(type: "boolean", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_house_members", x => new { x.house_id, x.user_id });
                    table.CheckConstraint("ck_house_members_contacts", "role = 'Coordinator' OR NOT sees_contacts");
                });

            migrationBuilder.CreateTable(
                name: "invitations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    email = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: true),
                    role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sees_contacts = table.Column<bool>(type: "boolean", nullable: false),
                    sees_codes = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invitations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "task_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    written_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_task_notes", x => x.id);
                    table.ForeignKey(
                        name: "fk_task_notes_maintenance_tasks_task_id",
                        column: x => x.task_id,
                        principalTable: "maintenance_tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "team_people",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    name = table.Column<string>(type: "text", nullable: true),
                    email = table.Column<string>(type: "text", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_team_people", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "notices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cleaning_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    leaves_on = table.Column<DateOnly>(type: "date", nullable: false),
                    before = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    mail_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notices", x => x.id);
                    table.ForeignKey(
                        name: "fk_notices_cleanings_cleaning_id",
                        column: x => x.cleaning_id,
                        principalTable: "cleanings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "code_views",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code_id = table.Column<Guid>(type: "uuid", nullable: true),
                    user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_code_views", x => x.id);
                    table.ForeignKey(
                        name: "fk_code_views_house_codes_code_id",
                        column: x => x.code_id,
                        principalTable: "house_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "invitation_houses",
                columns: table => new
                {
                    invitation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invitation_houses", x => new { x.invitation_id, x.house_id });
                    table.ForeignKey(
                        name: "fk_invitation_houses_invitations_invitation_id",
                        column: x => x.invitation_id,
                        principalTable: "invitations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_tasks_follow_up",
                table: "maintenance_tasks",
                column: "updated_at",
                filter: "follow_up");

            migrationBuilder.CreateIndex(
                name: "ix_cleaning_wishes_asked_at",
                table: "cleaning_wishes",
                column: "asked_at");

            migrationBuilder.CreateIndex(
                name: "ix_cleanings_house_id_leaves_on",
                table: "cleanings",
                columns: new[] { "house_id", "leaves_on" });

            migrationBuilder.CreateIndex(
                name: "ix_cleanings_planned",
                table: "cleanings",
                column: "leaves_on",
                filter: "state = 'Planned'");

            migrationBuilder.CreateIndex(
                name: "ix_cleanings_house_id_stay_id",
                table: "cleanings",
                columns: new[] { "house_id", "stay_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_code_views_code_id",
                table: "code_views",
                column: "code_id");

            migrationBuilder.CreateIndex(
                name: "ix_code_views_owner_id_at",
                table: "code_views",
                columns: new[] { "owner_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_house_codes_house_id",
                table: "house_codes",
                column: "house_id");

            migrationBuilder.CreateIndex(
                name: "ix_house_members_user_id",
                table: "house_members",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_invitations_expires_at",
                table: "invitations",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_invitations_owner_id_created_at",
                table: "invitations",
                columns: new[] { "owner_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_invitations_token_hash",
                table: "invitations",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_notices_cleaning_id",
                table: "notices",
                column: "cleaning_id");

            migrationBuilder.CreateIndex(
                name: "ix_notices_to_mail",
                table: "notices",
                column: "mail_at",
                filter: "mail_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_notices_user_id_created_at",
                table: "notices",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_task_notes_task_id_written_at",
                table: "task_notes",
                columns: new[] { "task_id", "written_at" });

            migrationBuilder.CreateIndex(
                name: "ix_team_people_owner_id_user_id",
                table: "team_people",
                columns: new[] { "owner_id", "user_id" },
                unique: true);

            foreach (string table in OfHouses)
            {
                migrationBuilder.Sql(
                    $"""
                     ALTER TABLE {table} ADD CONSTRAINT fk_{table}_houses_owner FOREIGN KEY (house_id, owner_id) REFERENCES houses (id, owner_id) ON DELETE CASCADE;
                     CREATE TRIGGER owner BEFORE INSERT OR UPDATE OF house_id ON {table} FOR EACH ROW EXECUTE FUNCTION house_owner();
                     """);
            }
            migrationBuilder.Sql(
                """
                -- Only someone who accepted an invitation of this owner can get one of their houses. Without the person the rights go too.
                ALTER TABLE house_members ADD CONSTRAINT fk_house_members_team_people FOREIGN KEY (owner_id, user_id)
                    REFERENCES team_people (owner_id, user_id) ON DELETE CASCADE;
                CREATE INDEX ix_house_members_owner_id_user_id ON house_members (owner_id, user_id);
                ALTER TABLE team_people ADD CONSTRAINT ck_team_people_other CHECK (owner_id <> user_id);

                -- A house goes with an invitation of the same owner, and a remark with a task of the same house.
                ALTER TABLE invitations ADD CONSTRAINT ak_invitations_id_owner_id UNIQUE (id, owner_id);
                ALTER TABLE invitation_houses ADD CONSTRAINT fk_invitation_houses_invitations_owner FOREIGN KEY (invitation_id, owner_id)
                    REFERENCES invitations (id, owner_id) ON DELETE CASCADE;
                ALTER TABLE maintenance_tasks ADD CONSTRAINT ak_maintenance_tasks_id_house_id UNIQUE (id, house_id);
                ALTER TABLE task_notes ADD CONSTRAINT fk_task_notes_maintenance_tasks_house FOREIGN KEY (task_id, house_id)
                    REFERENCES maintenance_tasks (id, house_id) ON DELETE CASCADE;

                -- One reminder for each day to clean, however many copies of the program look for them.
                CREATE UNIQUE INDEX ix_notices_tomorrow ON notices (user_id, cleaning_id, leaves_on) WHERE kind = 'Tomorrow';

                -- A house whose stays changed gets a new plan of its cleanings. A house without a cleaner has none. Whoever changes
                -- the stays has no right to this list, so the function runs as the tables' owner.
                CREATE FUNCTION ask_cleanings() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                DECLARE
                    asked uuid[];
                BEGIN
                    IF TG_TABLE_NAME = 'houses' THEN
                        asked := ARRAY[NEW.id];
                    ELSIF TG_OP = 'INSERT' THEN
                        asked := ARRAY[NEW.house_id];
                    ELSIF TG_OP = 'DELETE' THEN
                        asked := ARRAY[OLD.house_id];
                    ELSE
                        asked := ARRAY[OLD.house_id, NEW.house_id];
                    END IF;
                    -- With an update in place of nothing: it waits for a round that is just ending, so no change is missed.
                    INSERT INTO cleaning_wishes (house_id, owner_id, quiet, asked_at)
                    SELECT h.id, h.owner_id, false, now() FROM houses h
                    WHERE h.id = ANY (asked) AND EXISTS (SELECT FROM house_members m WHERE m.house_id = h.id AND m.role = 'Cleaner')
                    ORDER BY h.id
                    ON CONFLICT (house_id) DO UPDATE SET asked_at = cleaning_wishes.asked_at;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER cleanings_added AFTER INSERT OR DELETE ON bookings FOR EACH ROW EXECUTE FUNCTION ask_cleanings();
                CREATE TRIGGER cleanings_changed AFTER UPDATE ON bookings FOR EACH ROW
                    WHEN ((OLD.house_id, OLD.check_in, OLD.check_out, OLD.status) IS DISTINCT FROM (NEW.house_id, NEW.check_in, NEW.check_out, NEW.status))
                    EXECUTE FUNCTION ask_cleanings();
                CREATE TRIGGER cleanings_added AFTER INSERT OR DELETE ON tenancies FOR EACH ROW EXECUTE FUNCTION ask_cleanings();
                CREATE TRIGGER cleanings_changed AFTER UPDATE ON tenancies FOR EACH ROW
                    WHEN ((OLD.house_id, OLD.starts_on, OLD.ends_on) IS DISTINCT FROM (NEW.house_id, NEW.starts_on, NEW.ends_on))
                    EXECUTE FUNCTION ask_cleanings();
                CREATE TRIGGER cleanings_changed AFTER UPDATE ON houses FOR EACH ROW
                    WHEN ((OLD.archived, OLD.time_zone) IS DISTINCT FROM (NEW.archived, NEW.time_zone))
                    EXECUTE FUNCTION ask_cleanings();

                -- The first cleaner of a house gets its cleanings; when the last one goes, so do those still to come.
                CREATE FUNCTION ask_cleanings_of_member() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                DECLARE
                    h uuid := CASE WHEN TG_OP = 'DELETE' THEN OLD.house_id ELSE NEW.house_id END;
                BEGIN
                    INSERT INTO cleaning_wishes (house_id, owner_id, quiet, asked_at)
                    SELECT x.id, x.owner_id, (SELECT count(*) FROM house_members m WHERE m.house_id = x.id AND m.role = 'Cleaner') = 1, now()
                    FROM houses x WHERE x.id = h
                    ON CONFLICT (house_id) DO UPDATE SET asked_at = cleaning_wishes.asked_at;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER cleanings_of_member AFTER INSERT OR DELETE OR UPDATE OF role ON house_members FOR EACH ROW
                    EXECUTE FUNCTION ask_cleanings_of_member();

                -- How to reach a guest or tenant, for a coordinator whom the owner allows it. Everyone else gets nothing.
                CREATE FUNCTION team_contact(stay uuid) RETURNS TABLE (place text, owner_id character varying, phone text, email text)
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                    SELECT s.place, s.owner_id, s.phone, s.email
                    FROM (SELECT 'bookings.guest' AS place, b.owner_id, b.house_id, b.guest_phone AS phone, b.guest_email AS email
                          FROM bookings b WHERE b.id = stay AND b.status <> 'Cancelled'
                          UNION ALL
                          SELECT 'tenancies.tenant', t.owner_id, t.house_id, t.tenant_phone, t.tenant_email FROM tenancies t WHERE t.id = stay) s
                    JOIN house_members m ON m.house_id = s.house_id
                    WHERE m.user_id = NULLIF(current_setting('fbmcp.user', true), '') AND m.role = 'Coordinator' AND m.sees_contacts
                $$;

                -- A code, for someone whom the owner allows it. It is given out only together with the note of who asked.
                CREATE FUNCTION team_code(wanted uuid) RETURNS TABLE (owner_id character varying, code text)
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                DECLARE
                    c record;
                BEGIN
                    SELECT k.id, k.house_id, k.owner_id, k.code, m.user_id INTO c
                    FROM house_codes k JOIN house_members m ON m.house_id = k.house_id
                    WHERE k.id = wanted AND m.user_id = NULLIF(current_setting('fbmcp.user', true), '') AND m.sees_codes;
                    IF NOT FOUND THEN
                        RETURN;
                    END IF;
                    INSERT INTO code_views (id, house_id, owner_id, code_id, user_id, at) VALUES (gen_random_uuid(), c.house_id, c.owner_id, c.id, c.user_id, now());
                    RETURN QUERY SELECT c.owner_id, c.code;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP FUNCTION team_code(uuid);
                DROP FUNCTION team_contact(uuid);
                DROP FUNCTION ask_cleanings() CASCADE;
                DROP FUNCTION ask_cleanings_of_member() CASCADE;
                ALTER TABLE task_notes DROP CONSTRAINT fk_task_notes_maintenance_tasks_house;
                ALTER TABLE maintenance_tasks DROP CONSTRAINT ak_maintenance_tasks_id_house_id;
                """);

            migrationBuilder.DropTable(
                name: "cleaning_wishes");

            migrationBuilder.DropTable(
                name: "code_views");

            migrationBuilder.DropTable(
                name: "house_members");

            migrationBuilder.DropTable(
                name: "invitation_houses");

            migrationBuilder.DropTable(
                name: "notices");

            migrationBuilder.DropTable(
                name: "task_notes");

            migrationBuilder.DropTable(
                name: "team_people");

            migrationBuilder.DropTable(
                name: "house_codes");

            migrationBuilder.DropTable(
                name: "invitations");

            migrationBuilder.DropTable(
                name: "cleanings");

            migrationBuilder.DropIndex(
                name: "ix_maintenance_tasks_follow_up",
                table: "maintenance_tasks");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "maintenance_tasks");

            migrationBuilder.DropColumn(
                name: "follow_up",
                table: "maintenance_tasks");
        }
    }
}
