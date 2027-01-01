// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Conversations;
using Fbmcp.Messages.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Fbmcp.Messages.Tests;

/// <summary>What the database holds of the conversations with guests.</summary>
#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class EncryptionTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string Word = "Quetzalcoatl";

    private readonly MessagesApi _api = new() { Ai = "http://model.test" };

    public Task InitializeAsync() => _api.InitializeAsync();

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    private async Task<string> Get(string user, string path) => await _api.As(user).GetStringAsync(new Uri("/api/v1/conversations" + path, UriKind.Relative));

    /// <summary>A text column is encrypted, or it is here with the reason why it is not. Whoever adds one has to decide.</summary>
    [Fact]
    public async Task Every_text_is_encrypted_or_says_why_not()
    {
        string[] readable =
        [
            // Identifiers, made here or by the booking platforms.
            "AiChoice.UpdatedBy", "Conversation.Id", "Conversation.OwnerId", "Message.ConversationId", "Message.ExternalId", "Message.OwnerId", "OwnerKeyMark.Mark", "OwnerKeyMark.OwnerId",
            // Which it is, not what it says.
            "Conversation.DraftBasis",
            // Such as Airbnb.
            "Conversation.Platform",
        ];
        await _api.Do<MessagesDbContext>(db =>
        {
            List<string> all = [.. db.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                .Where(p => p.ClrType != typeof(Sealed) && !p.ClrType.IsEnum && Nullable.GetUnderlyingType(p.ClrType)?.IsEnum != true
                            && p.GetColumnType() is var c && (c.StartsWith("text", StringComparison.Ordinal) || c.StartsWith("character", StringComparison.Ordinal) || c.StartsWith("json", StringComparison.Ordinal)))
                .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}").Order(StringComparer.Ordinal)];
            Assert.Equal(readable.Order(StringComparer.Ordinal), all);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Somebody_with_a_copy_of_the_disk_reads_no_conversation()
    {
        _api.Crud.Talk("a", "host").Known = new ThreadHouse(true, new DateOnly(2026, 3, 15), null, [new ThreadFact($"The code is {Word}7.", null, null)]);
        _api.Crud.Say("a", MessageFrom.Guest, $"I am {Word}. What is the code?", _api.Time.Now.AddMinutes(-5), null, $"attachments/{Word}-1");
        await _api.Read();
        _api.Model.Understand = _ => ("en", false, [($"what {Word} wants", "F1")]);
        _api.Model.Reply = _ => $"Dear {Word}, it is {Word}7.";
        await _api.Do<Fbmcp.Messages.Drafts.DraftWork>(async w => Assert.True(await w.NextAsync(new Uri("http://model.test"), CancellationToken.None)));
        await _api.Do<MessagesDbContext>(async db =>
        {
            await db.Database.ExecuteSqlAsync($"ANALYZE");
            foreach (IEntityType t in db.Model.GetEntityTypes())
            {
                foreach (IProperty p in t.GetProperties().Where(p => p.ClrType == typeof(Sealed)))
                {
#pragma warning disable EF1002 // The names come from the model.
                    Assert.True(await db.Database.SqlQueryRaw<bool>($"SELECT EXISTS (SELECT FROM {t.GetTableName()} WHERE {p.GetColumnName()} LIKE 'e1:%') AS \"Value\"").SingleAsync(), $"{t.GetTableName()}.{p.GetColumnName()} is empty");
#pragma warning restore EF1002
                }
            }
        });
        Assert.Equal([], await _api.Database.FilesWithAsync(Word));

        string seen = await Get("host", "/a");
        Assert.Contains($"I am {Word}. What is the code?", seen, StringComparison.Ordinal);
        Assert.Contains($"Dear {Word}, it is {Word}7.", seen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversation_whose_house_goes_to_another_owner_is_read_anew_for_them()
    {
        _api.Crud.Talk("a", "host");
        _api.Crud.Say("a", MessageFrom.Guest, "Hello", _api.Time.Now.AddMinutes(-5));
        await _api.Read();
        _api.Crud.Talk("a", "else");
        _api.Crud.Say("a", MessageFrom.Guest, "Hello again", _api.Time.Now.AddMinutes(-4));
        await _api.Read();
        Assert.Contains("Hello again", await Get("else", "/a"), StringComparison.Ordinal);
        Assert.DoesNotContain("Hello", await Get("host", ""), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_was_readable_is_encrypted_and_opens_as_it_was()
    {
        var database = new TestDatabase(Environment.GetEnvironmentVariable("FBMCP_CRUD_TEST_POSTGRES") ?? "Host=localhost", "fbmcp_messages_up_");
        IConfigurationRoot settings = new ConfigurationBuilder().AddInMemoryCollection(database.Settings.Concat(TestKeys.Settings("messages"))).Build();
        await using MessagesDbContext db = new(new DbContextOptionsBuilder<MessagesDbContext>().UseNpgsql(database.As(TestDatabase.Owner)).UseSnakeCaseNamingConvention()
            .UseSealing(_api.Services, new RowSealer(_api.Services.GetRequiredService<OwnerKeys>(), new DatabaseSession())).Options);
        await database.CreateAsync();
        try
        {
            await db.GetService<IMigrator>().MigrateAsync("OwnerOnEveryRow");
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO conversations (id, owner_id, house_id, platform, guest_name, closed, last_at, complete, urgent, draft_attempts, draft, draft_basis)
                VALUES ('a', 'user-old', gen_random_uuid(), 'Airbnb', 'Quetzalcoatl', false, now(), true, false, 0, '{{"text": "Dear Quetzalcoatl", "questions": []}}', 'abc');
                INSERT INTO messages (id, conversation_id, external_id, "from", state, text, at, files, inquiry)
                VALUES (gen_random_uuid(), 'a', '1', 'Guest', 'Said', 'I am Quetzalcoatl', now(), ARRAY['x/"Quetzalcoatl", 1', 'y'], false),
                       (gen_random_uuid(), 'a', '2', 'Guest', 'Said', NULL, now() + interval '1 second', ARRAY[]::text[], false);
                ANALYZE;
                """);
            // While others can still see the readable rows, writing the tables anew would keep them: one looks at this
            // database, and one changes something in another database of the same server.
            await using NpgsqlConnection looks = new(database.As(TestDatabase.Worker)), changes = new(Environment.GetEnvironmentVariable("FBMCP_CRUD_TEST_POSTGRES") ?? "Host=localhost");
            await looks.OpenAsync();
            await changes.OpenAsync();
            await using NpgsqlTransaction look = await looks.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead), change = await changes.BeginTransactionAsync();
            await new NpgsqlCommand("SELECT 1 FROM pg_class", looks, look).ExecuteNonQueryAsync();
            await new NpgsqlCommand("SELECT pg_current_xact_id()", changes, change).ExecuteNonQueryAsync();
            Task setup = CrudHost.SetUpDatabaseAsync<MessagesDbContext>(settings, DatabaseRules.All, o => new(o));
            await Task.Delay(TimeSpan.FromSeconds(4));
            Assert.False(setup.IsCompleted);
            await look.CommitAsync();
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.False(setup.IsCompleted);
            await change.CommitAsync();
            await setup;

            Conversation c = await db.Conversations.AsNoTracking().Include(x => x.Messages.OrderBy(m => m.At)).SingleAsync();
            Assert.Equal((Word, null, "Dear " + Word), (c.GuestName?.Text, c.DraftBasis, JsonDocument.Parse(c.Draft!.Text).RootElement.GetProperty("text").GetString()));
            Assert.Equal(["I am " + Word, null], c.Messages.Select(m => m.Text?.Text));
            Assert.Equal([$"x/\"{Word}\", 1", "y"], c.Messages[0].FileList());
            Assert.Empty(c.Messages[1].FileList());
            Assert.Equal([], await database.FilesWithAsync(Word));
        }
        finally
        {
            await database.DropAsync();
        }
    }
}
