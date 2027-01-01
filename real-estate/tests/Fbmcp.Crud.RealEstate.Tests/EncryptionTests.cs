// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Security.Cryptography;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>What the database holds of people, and what happens when it cannot be opened.</summary>
#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class EncryptionTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string Word = "Quetzalcoatl";

    private readonly KeyServiceLine _line = new();
    private readonly ChannelApi _api;

    public EncryptionTests() => _api = new ChannelApi(settings: ("Keys:Url", _line.Url));

    public Task InitializeAsync() => _api.InitializeAsync();

    public async Task DisposeAsync()
    {
        await ((IAsyncLifetime)_api).DisposeAsync();
        _line.Dispose();
    }

    /// <summary>A new user each time: all tests share the key service.</summary>
    private static string Someone() => "crypt-" + Guid.NewGuid().ToString("N")[..10];

    private static HouseInput House(string word = "") => new("Seaside flat", "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2,
        null, null, RentalMode.ShortLet, 120m, null, word.Length == 0 ? null : word + " notes", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens",
        ContactEmail: word.Length == 0 ? "host@example.com" : word.ToLowerInvariant() + "@example.com", ContactPhone: "+30 210 5550199", City: "Athens", Country: "Greece");

    private static BookingInput Stay(DateOnly from, string guest) => new(guest, from, from.AddDays(3), 2, BookingChannel.Direct, 500m, 0m,
        BookingStatus.Confirmed, guest + " snores", new StayContactInput(guest.ToLowerInvariant().Replace(" ", ".", StringComparison.Ordinal) + "@example.com", "+30 210 5550199"));

    /// <summary>
    /// A text column is encrypted, or it is here with the reason why it is not. Whoever adds one has to decide.
    /// </summary>
    [Fact]
    public async Task Every_text_is_encrypted_or_says_why_not()
    {
        string[] readable =
        [
            // Identifiers, made here or by the booking platforms.
            "*.OwnerId", "AiChoice.UpdatedBy", "Booking.Code", "Booking.ExternalId", "Booking.RevisionId", "Tenancy.Code", "ChannelAccount.ExternalId", "ChannelLeftover.ExternalId",
            "ChannelLink.PropertyId", "ChannelLink.RatePlanId", "ChannelLink.RoomTypeId", "ChannelOwner.GroupId", "ChannelRequest.BookingId", "ChannelRequest.Id",
            "MessageThread.BookingExternalId", "MessageThread.Id", "MessageThread.Seen", "Review.Id", "Review.ReplyBy", "ReviewMention.ReviewId", "House.PlaceId", "OwnerKeyMark.Mark",
            "Cleaning.DoneBy", "CodeView.UserId", "HouseMember.UserId", "MaintenanceTask.CreatedBy", "Notice.UserId", "TaskNote.AuthorId", "TeamPerson.UserId",
            "CoOwner.UserId", "EndedOwner.UserId", "Invitation.InvitedBy", "SupportVisit.AllowedBy", "SupportVisit.StaffId",
            // Which it is, not what it says.
            "PersonMark.Fingerprint",
            // One of a few words: a currency, a platform, a language, a time zone.
            "*.Currency", "Booking.Source", "ChannelAccount.Platform", "Review.Platform", "Review.Language", "House.TimeZone", "Review.Scores", "Review.Tags",
            // Written by this program, about its own work.
            "ChannelBudget.Name", "ChannelLink.SendError", "ChannelLink.ReceiveError", "ChannelAccount.Error", "Review.ReplyError",
            // About the building. The owner sees it in lists that are sorted by it, and it is on the platforms' pages.
            "House.Name", "House.Address", "House.Neighbourhood", "House.City", "House.Country", "House.Postcode",
            // A subject such as "wifi". The database counts them.
            "ReviewMention.Topic", "MaintenanceTask.ReviewTopic",
        ];
        await _api.Db(db =>
        {
            List<string> all = [.. db.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                .Where(p => p.ClrType != typeof(Sealed) && !p.ClrType.IsEnum && Nullable.GetUnderlyingType(p.ClrType)?.IsEnum != true && IsText(p))
                .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}")];
            Assert.Equal([], all.Where(n => !readable.Contains(n) && !readable.Contains("*." + n.Split('.')[1])));
            Assert.Equal([], readable.Where(n => !all.Contains(n) && !all.Any(a => n == "*." + a.Split('.')[1])));
            return Task.CompletedTask;
        });

        static bool IsText(IProperty p) => p.GetColumnType() is var c && (c.StartsWith("text", StringComparison.Ordinal) || c.StartsWith("character", StringComparison.Ordinal) || c.StartsWith("json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Somebody_with_a_copy_of_the_disk_finds_nobody()
    {
        HttpClient c = _api.As(Someone());
        HouseDto h = await (await c.Post("/api/v1/houses", House(Word))).Read<HouseDto>();
        string at = "/api/v1/houses/" + h.Id;
        await (await c.Post(at + "/bookings", Stay(new(2026, 4, 1), Word + " Guest"))).Read<BookingDto>();
        await (await c.Post(at + "/tenancies", new TenancyInput(Word + " Tenant", new(2026, 6, 1), new(2026, 9, 1), 900m, null, 1, Word + " pays late", new StayContactInput("tenant.quetzalcoatl@example.com", "+30 210 5550199")))).Read<TenancyDto>();
        await (await c.Post(at + "/maintenance", new MaintenanceInput(Word + " broke the door", MaintenanceCategory.Other, MaintenancePriority.Normal, new(2026, 4, 9),
            MaintenanceStatus.Planned, Word + " Repairs", null, null, null, Recurrence.None, "Ask " + Word))).Read<MaintenanceSaved>();
        Guid task = Assert.Single(await (await c.GetAsync(at + "/maintenance")).Items<MaintenanceDto>()).Id;
        await (await c.Post($"{at}/maintenance/{task}/notes", new TaskNoteInput("It was " + Word))).Read<TaskNoteDto>();
        await (await c.Post("/api/v1/codes/" + h.Id, new CodeInput(Word + " door", Word + "8"))).Read<CodeDto>();
        string helper = Someone();
        await (await c.Post("/api/v1/team/invitations", new InvitationInput(helper + "@mail.test", Word + " cleans", HouseRole.Cleaner, [h.Id], false, false))).Read<InvitationDto>();
        Assert.True((await _api.As(helper, "member").Post("/api/v1/team/invitations/accept", new AcceptInput(_api.Mail.Invited[^1].Token))).IsSuccessStatusCode);
        Guid shared = (await (await c.Post("/api/v1/houses", House(Word))).Read<HouseDto>()).Id;
        string partner = Someone();
        await (await c.Post("/api/v1/team/invitations", new InvitationInput(partner + "@mail.test", null, HouseRole.CoOwner, [shared], false, false))).Read<InvitationDto>();
        Assert.True((await _api.As(partner, "member").Post("/api/v1/team/invitations/accept", new AcceptInput(_api.Mail.Invited[^1].Token))).IsSuccessStatusCode);
        await (await c.Post(at + "/ledger", new LedgerInput(new(2026, 3, 1), LedgerKind.Expense, LedgerCategory.Other, 5m, "Flowers for " + Word))).Read<LedgerDto>();
        await (await c.Post(at + "/facts", new FactInput($"The door code is {Word}7", Word + " asks?", "Not for " + Word, Word, FactAudience.Booked))).Read<FactDto>();
        await _api.Db(async db =>
        {
            db.Reviews.Add(new Review
            {
                Id = "r1",
                HouseId = h.Id,
                Platform = "Airbnb",
                WrittenAt = _api.Time.Now,
                GuestName = Word,
                Text = Word + " liked it",
                English = Word + " liked it",
                Reply = "Dear " + Word,
                ReplyEnglish = "Dear " + Word,
                ReplyState = ReplyState.Ready,
            });
            db.ReviewMentions.Add(new ReviewMention { ReviewId = "r1", Topic = "wifi", Good = true, Quote = Word });
            db.ChannelRequests.Add(new ChannelRequest { Id = "q1", HouseId = h.Id, GuestName = Word, MadeAt = _api.Time.Now });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlAsync($"ANALYZE");

            // Everything that is encrypted was filled in above, so nothing was forgotten here.
            foreach (IEntityType t in db.Model.GetEntityTypes())
            {
                foreach (IProperty p in t.GetProperties().Where(p => p.ClrType == typeof(Sealed) && p.Name is not ("ReservationCode" or "PlatformNotes")))
                {
#pragma warning disable EF1002 // The names come from the model.
                    Assert.True(await db.Database.SqlQueryRaw<bool>($"SELECT EXISTS (SELECT FROM {t.GetTableName()} WHERE {p.GetColumnName()} LIKE 'e1:%') AS \"Value\"").SingleAsync(), $"{t.GetTableName()}.{p.GetColumnName()} is empty");
#pragma warning restore EF1002
                }
            }
        });

        var found = new List<string>();
        foreach (string text in (string[])[Word, Word.ToUpperInvariant(), Word.ToLowerInvariant(), "210 5550199", "2105550199"])
        {
            found.AddRange((await _api.Database.FilesWithAsync(text)).Select(f => $"{text}: {f}"));
        }
        Assert.Equal([], found);
        // The owner sees all of it.
        Assert.Equal(Word + " Guest", Assert.Single(await (await c.GetAsync(at + "/bookings")).Items<BookingDto>()).GuestName);
        string everything = string.Concat(await Task.WhenAll(new[] { "/api/v1/houses/" + h.Id, at + "/facts", at + "/tenancies", at + "/maintenance", at + "/ledger", "/api/v1/reviews", "/api/v1/people" }
            .Select(u => c.GetStringAsync(new Uri(u, UriKind.Relative)))));
        foreach (string text in (string[])[" notes", " Guest", " Tenant", " pays late", " broke the door", " Repairs", "7", " asks?", " liked it"])
        {
            Assert.Contains(Word + text, everything, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task What_is_put_in_another_place_does_not_open()
    {
        string one = Someone(), two = Someone();
        HttpClient c = _api.As(one);
        HouseDto h = await (await c.Post("/api/v1/houses", House())).Read<HouseDto>(), other = await (await _api.As(two).Post("/api/v1/houses", House())).Read<HouseDto>();
        BookingDto a = await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 4, 1), "Ada"))).Read<BookingDto>();
        BookingDto b = await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 5, 1), "Bob"))).Read<BookingDto>();
        BookingDto theirs = await (await _api.As(two).Post($"/api/v1/houses/{other.Id}/bookings", Stay(new(2026, 5, 1), "Eve"))).Read<BookingDto>();

        async Task Refused(FormattableString swap)
        {
            await _api.Db(async db =>
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                await db.Database.ExecuteSqlAsync(swap);
                Booking row = await db.Bookings.AsNoTracking().SingleAsync(x => x.Id == a.Id);
                Assert.ThrowsAny<CryptographicException>(() => row.GuestName!.Text);
            });
        }

        await Refused($"UPDATE bookings SET guest_name = (SELECT guest_name FROM bookings WHERE id = {b.Id}) WHERE id = {a.Id}");
        await Refused($"UPDATE bookings SET guest_name = notes WHERE id = {a.Id}");
        await Refused($"UPDATE bookings SET guest_name = (SELECT guest_name FROM bookings WHERE id = {theirs.Id}) WHERE id = {a.Id}");
        await Refused($"UPDATE bookings SET guest_name = left(guest_name, 20) || 'AAAA' || substr(guest_name, 25) WHERE id = {a.Id}");
        // Readable text does not even get in, and a house keeps its owner.
        await _api.Db(async db =>
        {
            Assert.Equal("23514", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"UPDATE bookings SET guest_name = 'Ada' WHERE id = {a.Id}"))).SqlState);
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"UPDATE houses SET owner_id = {"user-" + two} WHERE id = {h.Id}"));
        });
    }

    [Fact]
    public async Task While_the_key_service_is_away_known_owners_go_on_and_the_others_are_told()
    {
        string known = Someone(), cold = Someone();
        HouseDto h = await (await _api.As(cold).Post("/api/v1/houses", House(Word))).Read<HouseDto>();
        await using var second = new ChannelApi(settings: ("Keys:Url", _line.Url)) { Beside = _api };
        await second.InitializeAsync();
        HouseDto k = await (await second.As(known).Post("/api/v1/houses", House(Word))).Read<HouseDto>();

        _line.Cut();
        // Also after the time in which a key is not asked for again.
        second.Time.Now = second.Time.Now.AddMinutes(20);
        await (await second.As(known).Post($"/api/v1/houses/{k.Id}/bookings", Stay(new(2026, 4, 1), "Ada"))).Read<BookingDto>();
        HttpResponseMessage read = await second.As(cold).GetAsync($"/api/v1/houses/{h.Id}"), write = await second.As(cold).Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 4, 1), "Ada"));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable), (read.StatusCode, write.StatusCode));
        Assert.Contains("Try again", await read.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        _line.Mend();
        second.Time.Now = second.Time.Now.AddSeconds(5);
        Assert.Equal(Word + " notes", (await (await second.As(cold).GetAsync($"/api/v1/houses/{h.Id}")).Read<HouseDto>()).Notes);
        // Nothing was saved by halves.
        Assert.Empty(await (await second.As(cold).GetAsync($"/api/v1/houses/{h.Id}/bookings")).Items<BookingDto>());
    }

    [Fact]
    public async Task A_booking_of_a_platform_takes_its_nights_also_without_the_key_service()
    {
        string owner = Someone();
        HouseDto h = await (await _api.As(owner).Post("/api/v1/houses", House())).Read<HouseDto>();
        string at = "/api/v1/houses/" + h.Id, property = "";
        await (await _api.As(owner).PostAsync(at + "/channel", null)).Read<ChannelStatusDto>();
        await _api.Round();
        await _api.Db(async db => property = (await db.Channels.SingleAsync(x => x.HouseId == h.Id)).PropertyId!);
        await using var second = new ChannelApi(settings: ("Keys:Url", _line.Url)) { Beside = _api, Channex = _api.Channex };
        await second.InitializeAsync();

        _line.Cut();
        _api.Channex.Sell(property, "b1", new(2026, 4, 10), new(2026, 4, 13));
        await second.Read();
        await second.Db(async db =>
        {
            Booking b = await db.Bookings.AsNoTracking().SingleAsync(x => x.HouseId == h.Id);
            Assert.Equal((new DateOnly(2026, 4, 10), null, null, 500m > 0m), (b.CheckIn, b.GuestName, b.RevisionId, b.GrossAmount > 0m));
            Assert.Null((await db.Channels.AsNoTracking().SingleAsync(x => x.HouseId == h.Id)).ReceiveError);
        });
        // Channex was not told, so it is still there to be read, and the nights are closed on the other platforms.
        Assert.Equal(1, _api.Channex.Waiting);
        await second.Send();
        Assert.Equal(0, _api.Channex.Free[(property, new(2026, 4, 11))]);

        _line.Mend();
        second.Time.Now = second.Time.Now.AddMinutes(2);
        await second.Read();
        Assert.Equal(0, _api.Channex.Waiting);
        BookingDto stay = Assert.Single(await (await second.As(owner).GetAsync(at + "/bookings")).Items<BookingDto>());
        Assert.NotEqual("Guest", stay.GuestName);
        await second.Db(async db =>
        {
            Assert.NotEmpty(await db.PersonMarks.Where(m => m.BookingId == stay.Id).ToListAsync());
            Assert.Equal(1, await db.People.CountAsync(p => p.OwnerId == "user-" + owner));
        });
    }

    [Fact]
    public async Task An_owner_whose_key_is_lost_gets_no_new_one_and_stops_nobody_else()
    {
        string lost = Someone(), fine = Someone();
        var property = new Dictionary<string, string>();
        foreach (string who in (string[])[lost, fine])
        {
            HouseDto h = await (await _api.As(who).Post("/api/v1/houses", House())).Read<HouseDto>();
            await (await _api.As(who).PostAsync($"/api/v1/houses/{h.Id}/channel", null)).Read<ChannelStatusDto>();
            await _api.Round();
            await _api.Db(async db => property[who] = (await db.Channels.SingleAsync(x => x.HouseId == h.Id)).PropertyId!);
        }
        // Another key than the one that is kept is as bad as none.
        await _api.Db(db => db.Database.ExecuteSqlAsync($"UPDATE owner_keys SET mark = 'gone' WHERE owner_id = {"user-" + lost}"));
        await using var second = new ChannelApi { Beside = _api, Channex = _api.Channex };
        await second.InitializeAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, (await second.As(lost).Post("/api/v1/houses", House())).StatusCode);
        _api.Channex.Sell(property[lost], "b1", new(2026, 4, 10), new(2026, 4, 13));
        _api.Channex.Sell(property[fine], "b2", new(2026, 4, 10), new(2026, 4, 13));
        await second.Read();

        await second.Db(async db =>
        {
            Assert.Null((await db.Bookings.AsNoTracking().SingleAsync(b => b.ExternalId == "b1")).GuestName);
            Assert.NotNull((await db.Bookings.AsNoTracking().SingleAsync(b => b.ExternalId == "b2")).GuestName);
            Assert.Equal("gone", await db.Set<OwnerKeyMark>().Where(k => k.OwnerId == "user-" + lost).Select(k => k.Mark).SingleAsync());
        });
    }
}
