// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>For whom a piece of work is done in the database, and that the service does not run with accounts that see too much.</summary>
public sealed class DatabaseAccountTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static void Postgres(DbContextOptionsBuilder o, string connection) => o.UseNpgsql(connection).UseSnakeCaseNamingConvention();

    private IConfigurationRoot Settings(params (string Name, string? Value)[] other) =>
        new ConfigurationBuilder().AddInMemoryCollection(api.Settings).AddInMemoryCollection(other.ToDictionary(o => o.Name, o => o.Value)).Build();

    private static async Task<List<string>> Owners(AsyncServiceScope scope)
    {
        await using (scope)
        {
            return await scope.ServiceProvider.GetRequiredService<RealEstateDbContext>().Houses.Select(h => h.OwnerId).Distinct().Order().ToListAsync();
        }
    }

    [Fact]
    public async Task One_connection_forgets_the_user_before_it_serves_the_next()
    {
        await api.Db(db => db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO houses (id, owner_id, name, address, currency, type, size_unit, tenure, rental_mode, archived, postcode, created_at, updated_at)
             SELECT gen_random_uuid(), o, 'A house', '', 'GBP', 'Flat', 'SquareMetres', 'Freehold', 'ShortLet', false, '', now(), now() FROM unnest(ARRAY['anna', 'ben']) o
             """));
        await using ServiceProvider services = new ServiceCollection()
            .AddFbmcpDatabase<RealEstateDbContext>(Settings(("ConnectionStrings:Database", api.Database.As(TestDatabase.User) + ";Maximum Pool Size=1")), DatabaseRules.All, Postgres)
            .BuildServiceProvider();
        IServiceScopeFactory scopes = services.GetRequiredService<IServiceScopeFactory>();
        AsyncServiceScope As(string? user)
        {
            AsyncServiceScope scope = scopes.CreateAsyncScope();
            if (user is not null)
            {
                scope.ServiceProvider.GetRequiredService<DatabaseSession>().ActAs(user);
            }
            return scope;
        }

        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(["anna"], await Owners(As("anna")));
            Assert.Empty(await Owners(As(null)));
            Assert.Equal(["ben"], await Owners(As("ben")));
        }
        Assert.Empty(await Owners(As("anna' OR '1'='1")));
        Assert.Equal(["anna", "ben"], (await Owners(scopes.CreateWorkerScope())).Where(o => o is "anna" or "ben"));
    }

    [Fact]
    public void One_piece_of_work_is_for_one_user()
    {
        var user = new DatabaseSession();
        user.ActAs("anna");
        user.ActAs("anna");
        Assert.Throws<InvalidOperationException>(() => user.ActAs("ben"));
        Assert.Throws<InvalidOperationException>(user.ActAsWorker);
        var worker = new DatabaseSession();
        worker.ActAsWorker();
        Assert.Throws<InvalidOperationException>(() => worker.ActAs("anna"));
    }

    [Theory]
    [InlineData("ConnectionStrings:Database", TestDatabase.Owner)]
    [InlineData("ConnectionStrings:Worker", TestDatabase.Owner)]
    [InlineData("ConnectionStrings:Database", TestDatabase.Worker)]
    [InlineData("ConnectionStrings:Team", TestDatabase.Owner)]
    [InlineData("ConnectionStrings:Team", TestDatabase.User)]
    [InlineData("ConnectionStrings:Team", TestDatabase.Worker)]
    public async Task The_service_does_not_start_with_an_account_that_sees_too_much(string setting, string account)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Check(DatabaseRules.All, (setting, api.Database.As(account))));
    }

    [Fact]
    public async Task The_service_starts_only_with_its_own_rules()
    {
        await Check(DatabaseRules.All);
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(new RowRules().Common("houses", Rights.All)));
        Assert.Contains("migrate", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_table_without_a_rule_stops_the_setup()
    {
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CrudHost.SetUpDatabaseAsync<RealEstateDbContext>(Settings(), new RowRules().Owned("houses"), o => new(o)));
        Assert.Contains("bookings", e.Message, StringComparison.Ordinal);
        // What was there still holds, and the setup can run again.
        await Check(DatabaseRules.All);
        await CrudHost.SetUpDatabaseAsync<RealEstateDbContext>(Settings(), DatabaseRules.All, o => new(o));
        await Check(DatabaseRules.All);
    }

    private async Task Check(RowRules rules, params (string Name, string? Value)[] other)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.AddConfiguration(Settings(other));
        builder.Services.AddFbmcpDatabase<RealEstateDbContext>(builder.Configuration, rules, Postgres);
        await using WebApplication app = builder.Build();
        await app.CheckDatabaseAsync();
    }
}
