using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <summary>
    /// Several people can own houses together, and an owner can let the support look at a house for a short time. The database
    /// itself keeps that nobody loses a house to others, and notes each look of the support.
    /// </summary>
    public partial class CoOwnersAndSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "invited_by",
                table: "invitations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "inviter_email",
                table: "invitations",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "co_owners",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    email = table.Column<string>(type: "text", nullable: false),
                    manages = table.Column<bool>(type: "boolean", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_co_owners", x => x.id);
                    table.CheckConstraint("ck_co_owners_other", "owner_id <> user_id");
                });

            migrationBuilder.CreateTable(
                name: "ended_owners",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ended_owners", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "support_visits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    code_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    allowed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    staff_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_support_visits", x => x.id);
                    table.CheckConstraint("ck_support_visits_time", "ends_at > created_at AND ends_at <= created_at + interval '72 hours'");
                });

            migrationBuilder.CreateTable(
                name: "support_looks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_support_looks", x => x.id);
                    table.ForeignKey(
                        name: "fk_support_looks_support_visits_visit_id",
                        column: x => x.visit_id,
                        principalTable: "support_visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "support_visit_houses",
                columns: table => new
                {
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    house_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_support_visit_houses", x => new { x.visit_id, x.house_id });
                    table.ForeignKey(
                        name: "fk_support_visit_houses_support_visits_visit_id",
                        column: x => x.visit_id,
                        principalTable: "support_visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_house_members_role",
                table: "house_members",
                sql: "role IN ('Coordinator', 'Cleaner')");

            migrationBuilder.CreateIndex(
                name: "ix_co_owners_manager",
                table: "co_owners",
                column: "owner_id",
                unique: true,
                filter: "manages");

            migrationBuilder.CreateIndex(
                name: "ix_co_owners_owner_id_user_id",
                table: "co_owners",
                columns: new[] { "owner_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_co_owners_user_id",
                table: "co_owners",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_ended_owners_user_id",
                table: "ended_owners",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_support_looks_visit_id_at",
                table: "support_looks",
                columns: new[] { "visit_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_support_visits_code_hash",
                table: "support_visits",
                column: "code_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_support_visits_ends_at",
                table: "support_visits",
                column: "ends_at");

            migrationBuilder.CreateIndex(
                name: "ix_support_visits_owner_id_created_at",
                table: "support_visits",
                columns: new[] { "owner_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_support_visits_staff_id",
                table: "support_visits",
                column: "staff_id");

            migrationBuilder.AddForeignKey(
                name: "fk_house_codes_houses_house_id",
                table: "house_codes",
                column: "house_id",
                principalTable: "houses",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            foreach (string table in new[] { "house_members", "house_codes", "code_views", "cleanings", "notices", "cleaning_wishes", "task_notes" })
            {
                // They go with their house when it gets another owner, as its stays already do.
                migrationBuilder.Sql(
                    $"""
                     ALTER TABLE {table} DROP CONSTRAINT fk_{table}_houses_owner;
                     ALTER TABLE {table} ADD CONSTRAINT fk_{table}_houses_owner FOREIGN KEY (house_id, owner_id) REFERENCES houses (id, owner_id)
                         ON UPDATE CASCADE ON DELETE CASCADE;
                     """);
            }
            migrationBuilder.Sql(
                """
                UPDATE invitations SET invited_by = owner_id;

                ALTER TABLE support_visits ADD CONSTRAINT ak_support_visits_id_owner_id UNIQUE (id, owner_id);
                ALTER TABLE support_looks ADD CONSTRAINT fk_support_looks_support_visits_owner FOREIGN KEY (visit_id, owner_id)
                    REFERENCES support_visits (id, owner_id) ON DELETE CASCADE;
                ALTER TABLE support_visit_houses ADD CONSTRAINT fk_support_visit_houses_support_visits_owner FOREIGN KEY (visit_id, owner_id)
                    REFERENCES support_visits (id, owner_id) ON DELETE CASCADE;
                ALTER TABLE support_visit_houses ADD CONSTRAINT fk_support_visit_houses_houses_owner FOREIGN KEY (house_id, owner_id)
                    REFERENCES houses (id, owner_id) ON DELETE CASCADE;
                CREATE INDEX ix_support_visit_houses_house_id ON support_visit_houses (house_id);
                CREATE TRIGGER owner BEFORE INSERT OR UPDATE OF house_id ON support_visit_houses FOR EACH ROW EXECUTE FUNCTION house_owner();

                -- An invitation to own a house too stays good when the house already went to a first co-owner.
                ALTER TABLE invitation_houses DROP CONSTRAINT fk_invitation_houses_houses_owner;
                ALTER TABLE invitation_houses ADD CONSTRAINT fk_invitation_houses_houses FOREIGN KEY (house_id) REFERENCES houses (id) ON DELETE CASCADE;

                -- For whom a user acts: themselves, and each owner they are one of.
                CREATE FUNCTION owners_of(person text) RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                    SELECT CASE WHEN person = '' THEN '' ELSE concat_ws(',', person, (SELECT string_agg(c.owner_id, ',' ORDER BY c.owner_id) FROM co_owners c WHERE c.user_id = person)) END
                $$;

                -- A house is only given to people who own together, and all who own it now are among them. So nobody loses a house this
                -- way, whatever a program asks for. Its place at the channel manager was in the former owner's group and is removed
                -- there. That is refused while a platform can still sell it, as when the house is deleted.
                CREATE FUNCTION house_gets_owner() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM co_owners c WHERE c.owner_id = NEW.owner_id) OR EXISTS (
                        SELECT 1 FROM (SELECT c.user_id FROM co_owners c WHERE c.owner_id = OLD.owner_id
                                       UNION ALL SELECT OLD.owner_id WHERE NOT EXISTS (SELECT 1 FROM co_owners c WHERE c.owner_id = OLD.owner_id)) now
                        WHERE NOT EXISTS (SELECT 1 FROM co_owners c WHERE c.owner_id = NEW.owner_id AND c.user_id = now.user_id)) THEN
                        RAISE EXCEPTION 'A house goes only to owners among whom all its owners are.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM channel_links l WHERE l.house_id = OLD.id AND (l.state = 'Open' OR EXISTS (SELECT 1 FROM channel_changes x WHERE x.house_id = OLD.id))) THEN
                        RAISE EXCEPTION 'The booking platforms can still sell this house.';
                    END IF;
                    INSERT INTO channel_leftovers (kind, external_id, owner_id, attempts)
                    SELECT 'Account', a.external_id, OLD.owner_id, 0 FROM channel_accounts a
                    WHERE a.house_id = OLD.id AND NOT EXISTS (SELECT 1 FROM channel_accounts o WHERE o.external_id = a.external_id AND o.house_id <> OLD.id)
                    UNION ALL
                    SELECT 'Property', l.property_id, OLD.owner_id, 0 FROM channel_links l WHERE l.house_id = OLD.id AND l.property_id IS NOT NULL
                    ON CONFLICT DO NOTHING;
                    DELETE FROM channel_accounts WHERE house_id = OLD.id;
                    DELETE FROM channel_requests WHERE house_id = OLD.id;
                    DELETE FROM channel_links WHERE house_id = OLD.id;
                    DELETE FROM support_visit_houses WHERE house_id = OLD.id;
                    -- To help at it, people are invited by the new owners.
                    UPDATE invitations i SET closed_at = now() FROM invitation_houses h
                    WHERE h.invitation_id = i.id AND h.house_id = OLD.id AND i.closed_at IS NULL AND i.role <> 'CoOwner';
                    RETURN NEW;
                END $$;
                CREATE TRIGGER gets_owner BEFORE UPDATE OF owner_id ON houses FOR EACH ROW WHEN (OLD.owner_id IS DISTINCT FROM NEW.owner_id) EXECUTE FUNCTION house_gets_owner();

                -- The only way in which a signed-in user changes whose a house is: no request may write an owner. They have to manage it.
                CREATE FUNCTION give_houses(ids uuid[], target text) RETURNS integer LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                DECLARE
                    me text := NULLIF(current_setting('fbmcp.user', true), '');
                    given integer;
                BEGIN
                    UPDATE houses h SET owner_id = target WHERE h.id = ANY (ids)
                        AND (h.owner_id = me OR EXISTS (SELECT 1 FROM co_owners c WHERE c.owner_id = h.owner_id AND c.user_id = me AND c.manages));
                    GET DIAGNOSTICS given = ROW_COUNT;
                    RETURN given;
                END $$;

                -- The service that keeps the conversations has to hear of the new owner.
                CREATE OR REPLACE FUNCTION house_changes_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE public.message_threads SET owner_id = NEW.owner_id, version = version + 1, retry_at = NULL
                    WHERE house_id = NEW.id AND owner_id IS DISTINCT FROM NEW.owner_id;
                    RETURN NULL;
                END $$;

                -- Whoever owns the houses does not help there any more.
                CREATE FUNCTION co_owner_comes() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                BEGIN
                    DELETE FROM team_people WHERE owner_id = NEW.owner_id AND user_id = NEW.user_id;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER comes AFTER INSERT ON co_owners FOR EACH ROW EXECUTE FUNCTION co_owner_comes();

                -- There is always someone who manages, and houses never stay without an owner. What the one who goes has opened for
                -- others closes with them.
                CREATE FUNCTION co_owner_goes() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM co_owners c WHERE c.owner_id = OLD.owner_id) AND EXISTS (SELECT 1 FROM houses h WHERE h.owner_id = OLD.owner_id) THEN
                        RAISE EXCEPTION 'The last one who owns houses cannot go.';
                    END IF;
                    IF OLD.manages THEN
                        UPDATE co_owners SET manages = true WHERE id = (SELECT c.id FROM co_owners c WHERE c.owner_id = OLD.owner_id ORDER BY c.added_at, c.id LIMIT 1);
                    END IF;
                    UPDATE invitations SET closed_at = now() WHERE owner_id = OLD.owner_id AND invited_by = OLD.user_id AND closed_at IS NULL;
                    UPDATE support_visits SET closed_at = now() WHERE owner_id = OLD.owner_id AND allowed_by = OLD.user_id AND closed_at IS NULL;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER goes AFTER DELETE ON co_owners FOR EACH ROW EXECUTE FUNCTION co_owner_goes();

                -- Everything of a person who deletes their account: what is theirs, and their name on what they did for others. Houses
                -- that others own too stay with them.
                -- False, and nothing is done, while a booking platform can still sell one of their houses.
                CREATE OR REPLACE FUNCTION forget_person(person text) RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                DECLARE
                    theirs text[];
                    one text;
                BEGIN
                    PERFORM 1 FROM co_owners c WHERE c.owner_id IN (SELECT m.owner_id FROM co_owners m WHERE m.user_id = person) ORDER BY c.id FOR UPDATE;
                    theirs := ARRAY(SELECT c.owner_id::text FROM co_owners c WHERE c.user_id = person
                                  AND NOT EXISTS (SELECT 1 FROM co_owners o WHERE o.owner_id = c.owner_id AND o.user_id <> person)) || person;
                    PERFORM 1 FROM houses h WHERE h.owner_id = ANY (theirs) ORDER BY h.id FOR UPDATE;
                    FOR one IN SELECT g FROM unnest(theirs) g ORDER BY g LOOP
                        PERFORM pg_advisory_xact_lock(hashtextextended(one, 1));
                    END LOOP;
                    IF EXISTS (SELECT 1 FROM channel_links l WHERE l.owner_id = ANY (theirs)
                               AND (l.state = 'Open' OR EXISTS (SELECT 1 FROM channel_changes c WHERE c.house_id = l.house_id))) THEN
                        RETURN false;
                    END IF;
                    INSERT INTO channel_leftovers (kind, external_id, owner_id, attempts)
                    SELECT DISTINCT 'Account', a.external_id, a.owner_id, 0 FROM channel_accounts a WHERE a.owner_id = ANY (theirs)
                    UNION ALL
                    SELECT 'Group', g.group_id, g.owner_id, 0 FROM channel_owners g WHERE g.owner_id = ANY (theirs)
                    ON CONFLICT DO NOTHING;
                    DELETE FROM channel_owners WHERE owner_id = ANY (theirs);
                    UPDATE message_threads SET gone = true, booking_external_id = NULL, seen = NULL, version = version + 1, retry_at = NULL
                    WHERE owner_id = ANY (theirs) AND NOT message_threads.gone;
                    DELETE FROM houses WHERE owner_id = ANY (theirs);
                    UPDATE message_threads SET owner_id = NULL WHERE owner_id = ANY (theirs);
                    DELETE FROM people WHERE owner_id = ANY (theirs);
                    DELETE FROM invitations WHERE owner_id = ANY (theirs);
                    DELETE FROM support_visits WHERE owner_id = ANY (theirs);
                    DELETE FROM team_people WHERE owner_id = ANY (theirs) OR user_id = person;
                    DELETE FROM notices WHERE user_id = person;
                    DELETE FROM code_views WHERE user_id = person;
                    UPDATE cleanings SET done_by = 'deleted' WHERE done_by = person;
                    UPDATE task_notes SET author_id = 'deleted' WHERE author_id = person;
                    UPDATE maintenance_tasks SET created_by = 'deleted' WHERE created_by = person;
                    UPDATE reviews SET reply_by = 'deleted' WHERE reply_by = person;
                    INSERT INTO ended_owners (owner_id, user_id, at) SELECT g, person, now() FROM unnest(theirs) g WHERE g <> person ON CONFLICT DO NOTHING;
                    DELETE FROM co_owners WHERE user_id = person;
                    UPDATE invitations SET invited_by = 'deleted', inviter_email = NULL WHERE invited_by = person;
                    UPDATE support_visits SET allowed_by = 'deleted' WHERE allowed_by = person;
                    UPDATE support_visits SET staff_id = 'deleted' WHERE staff_id = person;
                    DELETE FROM owner_keys WHERE owner_id = ANY (theirs);
                    RETURN true;
                END $$;

                -- The support uses a code. The first one who does is the only one who can, and it is no owner of the houses. Null: no.
                CREATE FUNCTION support_open(code bytea) RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                DECLARE
                    me text := NULLIF(current_setting('fbmcp.user', true), '');
                    v support_visits;
                BEGIN
                    SELECT * INTO v FROM support_visits s WHERE s.code_hash = code AND s.closed_at IS NULL AND s.ends_at > now() FOR UPDATE;
                    IF me IS NULL OR v.id IS NULL OR v.staff_id <> me OR v.owner_id = me OR v.allowed_by = me
                        OR EXISTS (SELECT 1 FROM co_owners c WHERE c.owner_id = v.owner_id AND c.user_id = me) THEN
                        RETURN NULL;
                    END IF;
                    IF v.staff_id IS NULL THEN
                        UPDATE support_visits SET staff_id = me WHERE id = v.id;
                        INSERT INTO support_looks (id, visit_id, owner_id, house_id, at) VALUES (gen_random_uuid(), v.id, v.owner_id, NULL, now());
                    END IF;
                    RETURN v.id;
                END $$;

                -- The visits that the signed-in one of the support may still make.
                CREATE FUNCTION support_visits_open() RETURNS TABLE (visit_id uuid, ends_at timestamptz, house_id uuid, name text)
                    LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                    SELECT v.id, v.ends_at, h.id, h.name::text
                    FROM support_visits v JOIN support_visit_houses x ON x.visit_id = v.id JOIN houses h ON h.id = x.house_id
                    WHERE v.staff_id = NULLIF(current_setting('fbmcp.user', true), '') AND v.closed_at IS NULL AND v.ends_at > now()
                    ORDER BY v.ends_at, h.name, h.id
                $$;

                -- A house as the support sees it, given out only together with the note that they looked. Nothing in it is encrypted for
                -- the owner: no name, contact, code, remark, message or text. The street address is left out too.
                -- Of an error only the first sentence, which is our own. What follows can be the platform's, and repeat what it was sent.
                CREATE FUNCTION support_house(visit uuid, house uuid) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
                DECLARE
                    v support_visits;
                BEGIN
                    SELECT s.* INTO v FROM support_visits s JOIN support_visit_houses x ON x.visit_id = s.id AND x.house_id = house
                    WHERE s.id = visit AND s.staff_id = NULLIF(current_setting('fbmcp.user', true), '') AND s.closed_at IS NULL AND s.ends_at > now();
                    IF NOT FOUND THEN
                        RETURN NULL;
                    END IF;
                    INSERT INTO support_looks (id, visit_id, owner_id, house_id, at) VALUES (gen_random_uuid(), v.id, v.owner_id, house, now());
                    RETURN (SELECT jsonb_build_object(
                        'id', h.id, 'name', h.name, 'city', h.city, 'country', h.country, 'type', h.type, 'rentalMode', h.rental_mode, 'bedrooms', h.bedrooms,
                        'maxGuests', h.max_guests, 'nightlyRate', h.nightly_rate, 'monthlyRent', h.monthly_rent, 'minNights', h.min_nights, 'currency', h.currency,
                        'timeZone', h.time_zone, 'archived', h.archived, 'createdAt', h.created_at, 'updatedAt', h.updated_at,
                        'hasContactEmail', h.contact_email IS NOT NULL, 'hasContactPhone', h.contact_phone IS NOT NULL,
                        'stays', COALESCE((SELECT jsonb_agg(s ORDER BY s."from" DESC) FROM (
                            SELECT 'Booking' AS kind, b.check_in AS "from", b.check_out AS "to", b.status, COALESCE(b.source, b.channel) AS platform, b.gross_amount AS amount, b.fees,
                                   b.external_id IS NOT NULL AS "fromPlatform", b.updated_at AS "updatedAt"
                            FROM bookings b WHERE b.house_id = h.id AND b.check_out > current_date - 365
                            UNION ALL
                            SELECT 'Tenancy', t.starts_on, t.ends_on, NULL, NULL, t.monthly_rent, NULL, false, t.updated_at
                            FROM tenancies t WHERE t.house_id = h.id AND (t.ends_on IS NULL OR t.ends_on > current_date - 365)
                            ORDER BY 2 DESC LIMIT 500) s), '[]'),
                        'channel', (SELECT jsonb_build_object('state', l.state, 'known', l.property_id IS NOT NULL, 'liveAt', l.live_at, 'nightsHeld', l.nights_held,
                                'waiting', (SELECT count(*) FROM channel_changes x WHERE x.house_id = h.id), 'lastSentAt', l.last_sent_at, 'lastReceivedAt', l.last_received_at,
                                'sendError', substring(l.send_error FROM '^[^.:]+'), 'receiveError', substring(l.receive_error FROM '^[^.:]+'), 'attempts', l.attempts, 'retryAt', l.retry_at)
                            FROM channel_links l WHERE l.house_id = h.id),
                        'accounts', COALESCE((SELECT jsonb_agg(jsonb_build_object('platform', a.platform, 'active', a.active, 'wrongAmount', a.wrong_amount, 'importedAt', a.imported_at,
                                'seenAt', a.seen_at, 'error', substring(a.error FROM '^[^.:]+')) ORDER BY a.platform) FROM channel_accounts a WHERE a.house_id = h.id), '[]'),
                        'money', COALESCE((SELECT jsonb_agg(m ORDER BY m.month DESC) FROM (
                            SELECT date_trunc('month', e.date)::date AS month, COALESCE(sum(e.amount) FILTER (WHERE e.kind = 'Income'), 0) AS income,
                                   COALESCE(sum(e.amount) FILTER (WHERE e.kind = 'Expense'), 0) AS expenses
                            FROM ledger_entries e WHERE e.house_id = h.id AND e.date > current_date - 365 GROUP BY 1) m), '[]'),
                        'tasks', COALESCE((SELECT jsonb_agg(t ORDER BY t."dueDate" DESC) FROM (
                            SELECT k.category, k.priority, k.due_date AS "dueDate", k.status, k.completed_on AS "completedOn"
                            FROM maintenance_tasks k WHERE k.house_id = h.id ORDER BY k.due_date DESC LIMIT 200) t), '[]'),
                        'cleanings', COALESCE((SELECT jsonb_agg(c ORDER BY c."leavesOn" DESC) FROM (
                            SELECT k.leaves_on AS "leavesOn", k.state, k.done_at AS "doneAt"
                            FROM cleanings k WHERE k.house_id = h.id ORDER BY k.leaves_on DESC LIMIT 200) c), '[]'),
                        'reviews', COALESCE((SELECT jsonb_agg(r ORDER BY r."writtenAt" DESC) FROM (
                            SELECT w.platform, w.score, w.written_at AS "writtenAt", w.replied, w.reply_state AS "replyState", substring(w.reply_error FROM '^[^.:]+') AS "replyError"
                            FROM reviews w WHERE w.house_id = h.id ORDER BY w.written_at DESC LIMIT 200) r), '[]'))
                        FROM houses h WHERE h.id = house);
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            // What several people own is encrypted for none of them alone, and the version before would show it to nobody.
            throw new NotSupportedException("Houses that several people own cannot go back to one owner.");
    }
}
