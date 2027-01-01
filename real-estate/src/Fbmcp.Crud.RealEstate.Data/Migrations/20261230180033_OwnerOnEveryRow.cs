// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <summary>
    /// Every record of a house also holds the house's owner, so that the row rules need no other table. The database fills it
    /// in, and a second foreign key keeps it the same as the house's.
    /// </summary>
    public partial class OwnerOnEveryRow : Migration
    {
        private static readonly string[] OfHouses =
        [
            "bookings", "tenancies", "night_prices", "maintenance_tasks", "ledger_entries", "house_facts", "channel_links", "channel_changes",
            "channel_accounts", "channel_requests", "reviews",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "ix_tenancies_code", table: "tenancies");
            migrationBuilder.DropIndex(name: "ix_bookings_code", table: "bookings");

            // An id alone is unique already. The foreign keys below need the pair.
            migrationBuilder.Sql(
                """
                ALTER TABLE houses ADD CONSTRAINT ak_houses_id_owner_id UNIQUE (id, owner_id);

                CREATE FUNCTION house_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    SELECT h.owner_id INTO NEW.owner_id FROM public.houses h WHERE h.id = NEW.house_id;
                    IF NOT FOUND THEN
                        RAISE foreign_key_violation USING MESSAGE = 'There is no such house for this user.';
                    END IF;
                    RETURN NEW;
                END $$;

                CREATE FUNCTION review_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    SELECT r.owner_id INTO NEW.owner_id FROM public.reviews r WHERE r.id = NEW.review_id;
                    IF NOT FOUND THEN
                        RAISE foreign_key_violation USING MESSAGE = 'There is no such review for this user.';
                    END IF;
                    RETURN NEW;
                END $$;

                -- A conversation outlives its house, so no foreign key passes a new owner on to it.
                CREATE FUNCTION house_changes_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE public.message_threads SET owner_id = NEW.owner_id WHERE house_id = NEW.id;
                    RETURN NULL;
                END $$;
                """);
            foreach (string table in OfHouses)
            {
                migrationBuilder.AddColumn<string>(name: "owner_id", table: table, type: "character varying(200)", maxLength: 200, nullable: true);
                migrationBuilder.Sql(
                    $"""
                     UPDATE {table} t SET owner_id = h.owner_id FROM houses h WHERE h.id = t.house_id;
                     ALTER TABLE {table} ALTER COLUMN owner_id SET NOT NULL,
                         ADD CONSTRAINT fk_{table}_houses_owner FOREIGN KEY (house_id, owner_id) REFERENCES houses (id, owner_id)
                             ON UPDATE CASCADE ON DELETE CASCADE;
                     CREATE TRIGGER owner BEFORE INSERT OR UPDATE OF house_id ON {table} FOR EACH ROW EXECUTE FUNCTION house_owner();
                     """);
            }
            migrationBuilder.AddColumn<string>(name: "owner_id", table: "review_mentions", type: "character varying(200)", maxLength: 200, nullable: true);
            migrationBuilder.AddColumn<string>(name: "owner_id", table: "message_threads", type: "character varying(200)", maxLength: 200, nullable: true);
            migrationBuilder.Sql(
                """
                ALTER TABLE reviews ADD CONSTRAINT ak_reviews_id_owner_id UNIQUE (id, owner_id);
                UPDATE review_mentions t SET owner_id = r.owner_id FROM reviews r WHERE r.id = t.review_id;
                ALTER TABLE review_mentions ALTER COLUMN owner_id SET NOT NULL,
                    ADD CONSTRAINT fk_review_mentions_reviews_owner FOREIGN KEY (review_id, owner_id) REFERENCES reviews (id, owner_id)
                        ON UPDATE CASCADE ON DELETE CASCADE;
                CREATE TRIGGER owner BEFORE INSERT OR UPDATE OF review_id ON review_mentions FOR EACH ROW EXECUTE FUNCTION review_owner();

                UPDATE message_threads t SET owner_id = h.owner_id FROM houses h WHERE h.id = t.house_id;
                -- Its house was deleted, and nobody has marked it since.
                UPDATE message_threads SET gone = true, version = version + 1 WHERE owner_id IS NULL AND NOT gone;
                CREATE TRIGGER owner BEFORE INSERT OR UPDATE OF house_id ON message_threads FOR EACH ROW EXECUTE FUNCTION house_owner();
                CREATE TRIGGER new_owner AFTER UPDATE OF owner_id ON houses FOR EACH ROW EXECUTE FUNCTION house_changes_owner();
                """);
            migrationBuilder.AddCheckConstraint(name: "ck_message_threads_owner", table: "message_threads", sql: "gone OR owner_id IS NOT NULL");

            // A stay's code is unique among the stays of its owner, who is the only one to see it.
            migrationBuilder.CreateIndex(name: "ix_tenancies_owner_id_code", table: "tenancies", columns: new[] { "owner_id", "code" }, unique: true);
            migrationBuilder.CreateIndex(name: "ix_bookings_owner_id_code", table: "bookings", columns: new[] { "owner_id", "code" }, unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "ix_tenancies_owner_id_code", table: "tenancies");
            migrationBuilder.DropIndex(name: "ix_bookings_owner_id_code", table: "bookings");
            migrationBuilder.DropCheckConstraint(name: "ck_message_threads_owner", table: "message_threads");
            migrationBuilder.Sql("DROP FUNCTION house_changes_owner() CASCADE; DROP FUNCTION house_owner() CASCADE; DROP FUNCTION review_owner() CASCADE;");
            foreach (string table in new[] { "review_mentions", "message_threads" }.Concat(OfHouses))
            {
                // With the row rules that name it.
                migrationBuilder.Sql($"ALTER TABLE {table} DROP COLUMN owner_id CASCADE;");
            }
            migrationBuilder.Sql("ALTER TABLE reviews DROP CONSTRAINT IF EXISTS ak_reviews_id_owner_id; ALTER TABLE houses DROP CONSTRAINT ak_houses_id_owner_id;");
            migrationBuilder.CreateIndex(name: "ix_tenancies_code", table: "tenancies", column: "code", unique: true);
            migrationBuilder.CreateIndex(name: "ix_bookings_code", table: "bookings", column: "code", unique: true);
        }
    }
}
