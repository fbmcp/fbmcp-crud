// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fbmcp.Messages.Data.Migrations
{
    /// <summary>
    /// Every message also holds the owner of its conversation, so that the row rules need no other table. The database fills
    /// it in, and a second foreign key keeps it the same, also when the conversation changes its owner.
    /// </summary>
    public partial class OwnerOnEveryRow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "owner_id", table: "messages", type: "character varying(64)", maxLength: 64, nullable: true);
            migrationBuilder.Sql(
                """
                -- An id alone is unique already. The foreign key below needs the pair.
                ALTER TABLE conversations ADD CONSTRAINT ak_conversations_id_owner_id UNIQUE (id, owner_id);
                UPDATE messages m SET owner_id = c.owner_id FROM conversations c WHERE c.id = m.conversation_id;
                ALTER TABLE messages ALTER COLUMN owner_id SET NOT NULL,
                    ADD CONSTRAINT fk_messages_conversations_owner FOREIGN KEY (conversation_id, owner_id) REFERENCES conversations (id, owner_id)
                        ON UPDATE CASCADE ON DELETE CASCADE;

                CREATE FUNCTION conversation_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    SELECT c.owner_id INTO NEW.owner_id FROM public.conversations c WHERE c.id = NEW.conversation_id;
                    IF NOT FOUND THEN
                        RAISE foreign_key_violation USING MESSAGE = 'There is no such conversation for this user.';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER owner BEFORE INSERT OR UPDATE OF conversation_id ON messages FOR EACH ROW EXECUTE FUNCTION conversation_owner();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION conversation_owner() CASCADE;");
            // With the row rules that name it.
            migrationBuilder.Sql("ALTER TABLE messages DROP COLUMN owner_id CASCADE;");
            migrationBuilder.Sql("ALTER TABLE conversations DROP CONSTRAINT ak_conversations_id_owner_id;");
        }
    }
}
