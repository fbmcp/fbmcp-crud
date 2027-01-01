// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Messages.Data.Migrations
{
    /// <summary>Makes room for encrypted texts. The setup step encrypts what is in these columns right after the migrations.</summary>
    public partial class Encryption : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE conversations ALTER COLUMN guest_name TYPE text, ALTER COLUMN draft TYPE text USING draft::text;
                -- It was made without a key, so it said something about what it was made of. These drafts are written again.
                UPDATE conversations SET draft_basis = NULL WHERE draft_basis IS NOT NULL;
                ALTER TABLE messages ALTER COLUMN files DROP NOT NULL, ALTER COLUMN files DROP DEFAULT,
                    ALTER COLUMN files TYPE text USING CASE WHEN cardinality(files) > 0 THEN array_to_json(files)::text END;

                CREATE TABLE owner_keys (
                    owner_id character varying(200) CONSTRAINT pk_owner_keys PRIMARY KEY,
                    mark character varying(32) NOT NULL,
                    created_at timestamp with time zone NOT NULL DEFAULT now());

                -- What was said is encrypted with the owner's key, so nobody else could read it.
                CREATE FUNCTION conversation_changes_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.owner_id IS DISTINCT FROM OLD.owner_id THEN
                        RAISE EXCEPTION 'A conversation cannot be given to another owner: it is encrypted for this one.';
                    END IF;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER new_owner AFTER UPDATE OF owner_id ON conversations FOR EACH ROW EXECUTE FUNCTION conversation_changes_owner();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new System.NotSupportedException("What is encrypted stays encrypted. Bring back a backup from before.");
    }
}
