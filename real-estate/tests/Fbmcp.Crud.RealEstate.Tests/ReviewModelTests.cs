// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>
/// The whole way of a review with real models. It runs only with <c>FBMCP_CRUD_REVIEW_SORT_URL</c>,
/// <c>FBMCP_CRUD_REVIEW_REPLY_URL</c> and <c>FBMCP_CRUD_REVIEWS</c>, a JSON list of <c>{ "id", "t" }</c>, and writes what
/// it found to <c>FBMCP_CRUD_REVIEWS_OUT</c>. The two servers need not run at the same time.
/// </summary>
public sealed class ReviewModelTests
{
    [Fact]
    public async Task Real_models_sort_and_answer()
    {
        if (Environment.GetEnvironmentVariable("FBMCP_CRUD_REVIEW_SORT_URL") is not { Length: > 0 } sort)
        {
            return;
        }
        string reply = Environment.GetEnvironmentVariable("FBMCP_CRUD_REVIEW_REPLY_URL")!, to = Environment.GetEnvironmentVariable("FBMCP_CRUD_REVIEWS_OUT")!;
        JsonArray reviews = JsonNode.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("FBMCP_CRUD_REVIEWS")!))!.AsArray();
        var api = new ChannelApi(false, ("Reviews", "true"), ("ReviewAi:SortUrl", sort), ("ReviewAi:ReplyUrl", reply)) { RealModel = true };
        await api.InitializeAsync();
        try
        {
            Guid house = Guid.CreateVersion7();
            await api.Do<RealEstateDbContext>(async db =>
            {
                DateTimeOffset now = api.Time.Now;
                db.Houses.Add(new House { Id = house, OwnerId = "user-host", Name = "Seaside flat", Address = "1 Shore Road", Postcode = "", Currency = "EUR", CreatedAt = now, UpdatedAt = now });
                db.Reviews.AddRange(reviews.Select((r, i) => new Review
                {
                    Id = r!["id"]!.ToString(),
                    HouseId = house,
                    Platform = "Airbnb",
                    Text = r["t"]!.GetValue<string>(),
                    WrittenAt = now.AddMinutes(-i),
                    Scores = "{}",
                }));
                await db.SaveChangesAsync();
            });
            bool more = true;
            var down = new List<string>();
            while (more && down.Count < 240)
            {
                try
                {
                    await api.Do<ReviewWork>(async w => more = await w.NextAsync(CancellationToken.None));
                }
                catch (ModelDownException e)
                {
                    down.Add(e.GetBaseException().Message);
                    await Task.Delay(500);
                }
            }
            PageOf<ReviewDto> all = await (await api.As("host").GetAsync("/api/v1/reviews?pageSize=500")).Read<PageOf<ReviewDto>>();
            await File.WriteAllTextAsync(to, JsonSerializer.Serialize(all.Items));
            int tries = 0;
            await api.Do<RealEstateDbContext>(async db => tries = await db.Reviews.SumAsync(r => r.Attempts));
            string failed = string.Create(CultureInfo.InvariantCulture, $"{tries} answers were no use; the servers were away: {string.Join(" | ", down.CountBy(d => d).Select(d => $"{d.Value}x {d.Key}"))}");
            Assert.All(all.Items, r => Assert.True(r.Sorted && (r.Language is null or "en" || r.Reply.English is not null), $"Review {r.Id} is not finished. {failed}"));
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }
}
