// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>An installation whose database still holds readable texts.</summary>
public sealed class EncryptionUpgradeTests : IAsyncLifetime
{
    private readonly TestDatabase _database = new(Environment.GetEnvironmentVariable("FBMCP_CRUD_TEST_POSTGRES") ?? "Host=localhost", "fbmcp_crud_re_up_");
    private readonly ServiceProvider _services;

    public EncryptionUpgradeTests() => _services = new ServiceCollection().AddSealing(Settings(TestKeys.Settings("houses"))).BuildServiceProvider();

    private IConfigurationRoot Settings(IEnumerable<KeyValuePair<string, string?>> keys) =>
        new ConfigurationBuilder().AddInMemoryCollection(_database.Settings.Concat(keys)).Build();

    private RealEstateDbContext Db() => new(new DbContextOptionsBuilder<RealEstateDbContext>()
        .UseNpgsql(_database.As(TestDatabase.Owner)).UseSnakeCaseNamingConvention()
        .UseSealing(_services, new RowSealer(_services.GetRequiredService<OwnerKeys>(), new DatabaseSession())).Options);

    private Task SetUpAsync(IEnumerable<KeyValuePair<string, string?>>? keys = null) =>
        CrudHost.SetUpDatabaseAsync<RealEstateDbContext>(Settings(keys ?? TestKeys.Settings("houses")), DatabaseRules.All, o => new(o), PersonMarks.SealAsync);

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        await using RealEstateDbContext db = Db();
        await db.GetService<IMigrator>().MigrateAsync("HouseFacts");
        Guid house = Guid.NewGuid(), let = Guid.NewGuid();
        string[] names = ["José García", "Garcia Jose", "O'Brien-Smith,  ANNA", "Μαρία Παπαδοπούλου", " . "];
        string?[] phones = ["+44 (0) 7700 900123", "0044 7700-900123", "07700 900123", "+30 ***", null];
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO houses (id, owner_id, name, address, currency, type, size_unit, tenure, rental_mode, archived, postcode, notes, created_at, updated_at)
             VALUES ({house}, 'user-old', 'Old', '1 Shore Road', 'GBP', 'Flat', 'SquareMetres', 'Freehold', 'ShortLet', false, '', 'The key is under the pot', now(), now())
             """);
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO bookings (id, house_id, guest_name, guest_phone, check_in, check_out, channel, gross_amount, fees, status, created_at, updated_at)
             SELECT gen_random_uuid(), {house}, n, p, date '2026-01-01' + i::int, date '2026-01-02' + i::int, 'Airbnb', 100, 0, 'Confirmed', now(), now()
             FROM unnest({names}, {phones}) WITH ORDINALITY AS x(n, p, i)
             """);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO tenancies (id, house_id, tenant_name, starts_on, monthly_rent, rent_day, created_at, updated_at) VALUES ({let}, {house}, 'Grace Hopper', date '2026-06-01', 900, 1, now(), now())");
        // More rows than are encrypted at a time.
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO ledger_entries (id, house_id, date, kind, category, amount, description, created_at, updated_at)
             SELECT gen_random_uuid(), {house}, date '2026-01-01', 'Expense', 'Other', 5, 'Paid to the plumber ' || i, now(), now() FROM generate_series(1, 2500) i
             """);
        // PostgreSQL keeps samples of what is in a column.
        await db.Database.ExecuteSqlAsync($"ANALYZE");
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _database.DropAsync();
    }

    [Fact]
    public async Task What_was_readable_is_encrypted_and_opens_as_it_was()
    {
        await SetUpAsync();
        await using RealEstateDbContext db = Db();
        List<Booking> bookings = await db.Bookings.AsNoTracking().OrderBy(b => b.CheckIn).ToListAsync();
        Tenancy tenancy = await db.Tenancies.AsNoTracking().SingleAsync();

        Assert.Equal(["José García", "Garcia Jose", "O'Brien-Smith,  ANNA", "Μαρία Παπαδοπούλου", " . "], bookings.Select(b => b.GuestName!.Text));
        Assert.Equal(["+44 (0) 7700 900123", "0044 7700-900123", "07700 900123", "+30 ***", null], bookings.Select(b => b.GuestPhone?.Text));
        Assert.Equal("Grace Hopper", tenancy.TenantName!.Text);
        Assert.Equal("The key is under the pot", (await db.Houses.AsNoTracking().SingleAsync()).Notes?.Text);
        Assert.Equal(Enumerable.Range(1, 2500).Select(i => $"Paid to the plumber {i}").Order(), (await db.Ledger.AsNoTracking().ToListAsync()).Select(e => e.Description!.Text).Order());

        // Not even in the space that the old rows took, nor in what PostgreSQL notes about the columns.
        var found = new List<string>();
        foreach (string text in (string[])["García", "Garcia Jose", "GARCIA", "7700 900123", "7700900123", "Hopper", "HOPPER", "under the pot", "plumber"])
        {
            found.AddRange((await _database.FilesWithAsync(text)).Select(f => $"{text}: {f}"));
        }
        Assert.Equal([], found);
        Assert.NotEmpty(await _database.FilesWithAsync("Shore Road"));

        List<IStay> stays = [.. bookings, tenancy];
        Assert.All(stays, s => Assert.Matches("^[2-9B-DF-HJKMNP-TV-XZ]{4}-[2-9B-DF-HJKMNP-TV-XZ]{4}$", s.Code));
        Assert.Equal(6, stays.Select(s => s.Code).Distinct().Count());
        Assert.Equal(6, stays.Select(s => s.PersonId).Distinct().Count());
        // What the upgrade writes is what a save writes, so saving a stay again changes nothing.
        OwnerKey key = (await _services.GetRequiredService<OwnerKeys>().FindAsync("user-old"))!;
        List<PersonMark> marks = await db.PersonMarks.AsNoTracking().ToListAsync();
        foreach (IStay s in stays)
        {
            List<PersonMark> had = marks.FindAll(m => m.BookingId == s.Id || m.TenancyId == s.Id);
            Assert.Equal(PersonMarks.Of(s, key).Select(m => (m.Kind, m.Fingerprint, m.Name?.Text)).ToHashSet(), had.Select(m => (m.Kind, m.Fingerprint, m.Name?.Text)).ToHashSet());
            Assert.All(had, m => Assert.Equal((s.PersonId, "user-old"), (m.PersonId, m.OwnerId)));
        }
    }

    [Fact]
    public async Task Without_the_key_service_nothing_is_changed_and_the_next_try_finishes()
    {
        KeyValuePair<string, string?>[] away = [.. TestKeys.Settings("houses").Where(s => s.Key != "Keys:Url"), new("Keys:Url", "https://127.0.0.1:1")];
        await Assert.ThrowsAsync<KeysUnavailableException>(() => SetUpAsync(away));
        await using (RealEstateDbContext db = Db())
        {
            Assert.Equal(2500, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM ledger_entries WHERE description LIKE 'Paid to%'").SingleAsync());
        }
        await SetUpAsync();
        await SetUpAsync();
        await using (RealEstateDbContext db = Db())
        {
            Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM ledger_entries WHERE description NOT LIKE 'e1:%'").SingleAsync());
        }
    }

    [Fact]
    public async Task A_key_service_with_other_keys_stops_the_setup()
    {
        await SetUpAsync();
        await using RealEstateDbContext db = Db();
        await db.Database.ExecuteSqlAsync($"UPDATE owner_keys SET mark = 'another'");
        await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(() => SetUpAsync());
    }
}
