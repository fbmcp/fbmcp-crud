// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Messages.Data.Migrations
{
    /// <summary>A conversation can go to people who own its house together, and only in the work that encrypts it for them.</summary>
    public partial class CoOwners : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION conversation_changes_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.owner_id IS DISTINCT FROM OLD.owner_id AND current_setting('fbmcp.moves', true) IS DISTINCT FROM 'on' THEN
                        RAISE EXCEPTION 'A conversation is given to another owner only when its texts are encrypted for them in the same step.';
                    END IF;
                    RETURN NULL;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            // What several people own is encrypted for none of them alone, and the version before would show it to nobody.
            throw new System.NotSupportedException("Conversations of houses that several people own cannot go back to one owner.");
    }
}
