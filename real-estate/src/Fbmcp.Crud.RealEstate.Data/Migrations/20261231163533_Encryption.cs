// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Crud.RealEstate.Data.Migrations
{
    /// <summary>
    /// Makes room for encrypted texts. The setup step encrypts what is in these columns right after the migrations, and
    /// turns what people are recognised by into fingerprints.
    /// </summary>
    public partial class Encryption : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Encrypted, a text is longer. The program limits what is typed in.
            migrationBuilder.Sql(
                """
                ALTER TABLE houses ALTER COLUMN notes TYPE text, ALTER COLUMN contact_email TYPE text, ALTER COLUMN contact_phone TYPE text;
                ALTER TABLE bookings ALTER COLUMN guest_name TYPE text, ALTER COLUMN guest_name DROP NOT NULL,
                    ALTER COLUMN guest_email TYPE text, ALTER COLUMN guest_phone TYPE text, ALTER COLUMN notes TYPE text,
                    ALTER COLUMN platform_notes TYPE text, ALTER COLUMN reservation_code TYPE text;
                ALTER TABLE tenancies ALTER COLUMN tenant_name TYPE text, ALTER COLUMN tenant_email TYPE text,
                    ALTER COLUMN tenant_phone TYPE text, ALTER COLUMN notes TYPE text;
                ALTER TABLE maintenance_tasks ALTER COLUMN title TYPE text, ALTER COLUMN vendor TYPE text, ALTER COLUMN notes TYPE text;
                ALTER TABLE ledger_entries ALTER COLUMN description TYPE text;
                ALTER TABLE reviews ALTER COLUMN guest_name TYPE text;
                ALTER TABLE channel_requests ALTER COLUMN guest_name TYPE text;

                DROP INDEX ix_person_marks_owner_id_kind_value;
                ALTER TABLE person_marks RENAME COLUMN value TO name;
                ALTER TABLE person_marks ALTER COLUMN name TYPE text, ALTER COLUMN name DROP NOT NULL,
                    ADD COLUMN fingerprint character varying(44) NOT NULL DEFAULT '';
                CREATE INDEX ix_person_marks_owner_id_kind_fingerprint ON person_marks (owner_id, kind, fingerprint);

                CREATE TABLE owner_keys (
                    owner_id character varying(200) CONSTRAINT pk_owner_keys PRIMARY KEY,
                    mark character varying(32) NOT NULL,
                    created_at timestamp with time zone NOT NULL DEFAULT now());

                -- What a house has is encrypted with its owner's key, so nobody else could read it.
                CREATE OR REPLACE FUNCTION house_changes_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.owner_id IS DISTINCT FROM OLD.owner_id THEN
                        RAISE EXCEPTION 'A house cannot be given to another owner: its data is encrypted for this one.';
                    END IF;
                    RETURN NULL;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new System.NotSupportedException("What is encrypted stays encrypted. Bring back a backup from before.");
    }
}
