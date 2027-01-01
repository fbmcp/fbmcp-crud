// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>Who stays: contact details, codes, and which stays are one person's.</summary>
public sealed class PeopleTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private const string Phone = "+44 7700 900123";

    private static async Task<string> House(HttpClient c, string name = "Seaside flat") =>
        "/api/v1/houses/" + (await (await c.Post("/api/v1/houses", new HouseInput(name, "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2,
            null, null, RentalMode.ShortLet, 120m, null, null, Currency: "GBP"))).Read<HouseDto>()).Id;

    private static BookingInput Stay(string guest, int month, string? phone = null, string? email = null) => new(
        guest, new(2026, month, 1), new(2026, month, 5), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, null,
        phone is null && email is null ? null : new StayContactInput(email, phone));

    /// <summary>Saves a booking and returns its address.</summary>
    private static async Task<string> Book(HttpClient c, string house, BookingInput input) =>
        $"{house}/bookings/{(await (await c.Post(house + "/bookings", input)).Read<BookingDto>()).Id}";

    private static async Task<StayContactDto> Contact(HttpClient c, string stay) => await (await c.GetAsync(stay + "/contact")).Read<StayContactDto>();

    private static Guid Id(string stay) => Guid.Parse(stay[(stay.LastIndexOf('/') + 1)..]);

    private Task Db(Func<RealEstateDbContext, Task> what) => api.Db(what);

    private async Task<(int People, int Marks)> Kept(string user)
    {
        (int, int) n = default;
        string owner = "user-" + user;
        await Db(async db => n = (await db.People.CountAsync(p => p.OwnerId == owner), await db.PersonMarks.CountAsync(m => m.OwnerId == owner)));
        return n;
    }

    [Fact]
    public async Task Every_stay_has_its_own_code_that_never_changes()
    {
        HttpClient c = api.As("people-code");
        string h = await House(c);
        string booking = await Book(c, h, Stay("Ada Lovelace", 4));
        TenancyDto let = await (await c.Post(h + "/tenancies", new TenancyInput("Grace Hopper", new(2026, 6, 1), null, 900m, null, 1, null))).Read<TenancyDto>();
        string code = (await Contact(c, booking)).Code;
        Assert.Matches("^[2-9B-DF-HJKMNP-TV-XZ]{4}-[2-9B-DF-HJKMNP-TV-XZ]{4}$", code);
        Assert.NotEqual(code, (await Contact(c, $"{h}/tenancies/{let.Id}")).Code);
        await (await c.Put(booking, Stay("Ada King", 5, Phone))).Read<BookingDto>();
        Assert.Equal(code, (await Contact(c, booking)).Code);
    }

    [Fact]
    public async Task A_contact_is_kept_until_it_is_replaced_and_is_in_no_list()
    {
        HttpClient c = api.As("people-contact");
        string h = await House(c);
        string b = await Book(c, h, Stay("Ada Lovelace", 4, Phone, "ada@example.test"));
        await (await c.Put(b, Stay("Ada Lovelace", 4) with { Notes = "Late" })).Read<BookingDto>();
        StayContactDto contact = await Contact(c, b);
        Assert.Equal((Phone, "ada@example.test"), (contact.Phone, contact.Email));

        TenancyInput let = new("Grace Hopper", new(2026, 6, 1), null, 900m, null, 1, null, new StayContactInput("grace@example.test", "0030 210 0000000"));
        string t = $"{h}/tenancies/{(await (await c.Post(h + "/tenancies", let)).Read<TenancyDto>()).Id}";
        await (await c.Put(t, let with { Contact = null, RentDay = 5 })).Read<TenancyDto>();
        Assert.Equal(("0030 210 0000000", "grace@example.test"), ((await Contact(c, t)).Phone, (await Contact(c, t)).Email));

        foreach (string list in new[] { h + "/bookings", h + "/tenancies", "/api/v1/people", "/api/v1/tenancies", "/api/v1/calendar?from=2026-04-01&to=2026-05-01" })
        {
            string body = await c.GetStringAsync(list);
            Assert.DoesNotContain("example.test", body, StringComparison.Ordinal);
            Assert.DoesNotContain("900123", body, StringComparison.Ordinal);
            Assert.DoesNotContain(contact.Code, body, StringComparison.Ordinal);
        }

        await (await c.Put(b, Stay("Ada Lovelace", 4) with { Contact = new StayContactInput() })).Read<BookingDto>();
        Assert.Equal((null, null), ((await Contact(c, b)).Phone, (await Contact(c, b)).Email));
    }

    [Theory]
    [InlineData("07700 900123", null)]
    [InlineData("+44", null)]
    [InlineData("+44 call me 7700900123", null)]
    [InlineData(null, "ada at example")]
    public async Task A_contact_that_reaches_nobody_is_refused(string? phone, string? email)
    {
        HttpClient c = api.As("people-refused");
        string h = await House(c);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post(h + "/bookings", Stay("Ada", 4, phone, email))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post(h + "/tenancies",
            new TenancyInput("Ada", new(2026, 6, 1), null, 900m, null, 1, null, new StayContactInput(email, phone)))).StatusCode);
    }

    [Fact]
    public async Task A_guest_who_returns_is_recognised_in_every_house_of_the_owner()
    {
        HttpClient c = api.As("people-returning");
        string h = await House(c), other = await House(c, "Villa");
        string first = await Book(c, h, Stay("José García", 4, Phone));
        string again = await Book(c, other, Stay("Garcia Jose", 5, "0044 (0) 7700-900123"));
        TenancyDto let = await (await c.Post(h + "/tenancies",
            new TenancyInput("Jose Garcia", new(2026, 6, 1), null, 900m, null, 1, null, new StayContactInput(Phone: Phone)))).Read<TenancyDto>();
        StayContactDto contact = await Contact(c, first);
        Assert.Equal([let.Id, Id(again)], contact.OtherStays.Select(s => s.Id));
        Assert.Equal(("Villa", StayKind.Booking, false), (contact.OtherStays[1].HouseName, contact.OtherStays[1].Kind, contact.OtherStays[1].Cancelled));
        Assert.Empty(contact.MaybeSame);

        HttpClient stranger = api.As("people-returning-other");
        string theirs = await Book(stranger, await House(stranger), Stay("José García", 4, Phone));
        StayContactDto apart = await Contact(stranger, theirs);
        Assert.Empty(apart.OtherStays);
        Assert.Empty(apart.MaybeSame);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Post(theirs + "/same-person", new SamePersonInput(Id(first)))).StatusCode);
    }

    [Fact]
    public async Task A_name_or_a_shared_phone_alone_is_only_suggested_and_the_owner_decides()
    {
        HttpClient c = api.As("people-suggested");
        string h = await House(c);
        string maria = await Book(c, h, Stay("Maria Papadopoulou", 4, Phone));
        string sameName = await Book(c, h, Stay("Maria Papadopoulou", 5));
        string samePhone = await Book(c, h, Stay("Nikos Papadopoulos", 6, Phone));
        StayContactDto contact = await Contact(c, maria);
        Assert.Empty(contact.OtherStays);
        Assert.Equal([Id(samePhone), Id(sameName)], contact.MaybeSame.Select(s => s.Id));

        contact = await (await c.Post(maria + "/same-person", new SamePersonInput(Id(sameName)))).Read<StayContactDto>();
        Assert.Equal([Id(sameName)], contact.OtherStays.Select(s => s.Id));
        Assert.Equal([Id(samePhone)], contact.MaybeSame.Select(s => s.Id));
        Assert.Equal((2, 5), await Kept("people-suggested"));

        // The decision stays when a stay is saved again, also with other details.
        await (await c.Put(sameName, Stay("Maria Papadopoulou", 5, "+30 210 0000000"))).Read<BookingDto>();
        Assert.Equal([Id(maria)], (await Contact(c, sameName)).OtherStays.Select(s => s.Id));

        contact = await (await c.PostAsync(new Uri(sameName + "/other-person", UriKind.Relative), null)).Read<StayContactDto>();
        Assert.Empty(contact.OtherStays);
        await (await c.Put(sameName, Stay("Maria Papadopoulou", 5) with { Notes = "Late" })).Read<BookingDto>();
        Assert.Empty((await Contact(c, sameName)).OtherStays);
    }

    [Fact]
    public async Task One_word_is_no_full_name()
    {
        HttpClient c = api.As("people-guest");
        string h = await House(c);
        string a = await Book(c, h, Stay("Guest", 4));
        await Book(c, h, Stay("Guest", 5));
        Assert.Empty((await Contact(c, a)).MaybeSame);
    }

    [Fact]
    public async Task A_corrected_phone_recognises_and_the_wrong_one_is_forgotten()
    {
        HttpClient c = api.As("people-corrected");
        string h = await House(c);
        string first = await Book(c, h, Stay("Ada Lovelace", 4, Phone));
        string typo = await Book(c, h, Stay("Ada Lovelace", 5, "+44 7700 900999"));
        Assert.Empty((await Contact(c, first)).OtherStays);
        await (await c.Put(typo, Stay("Ada Lovelace", 5, Phone))).Read<BookingDto>();
        Assert.Equal([Id(typo)], (await Contact(c, first)).OtherStays.Select(s => s.Id));
        Assert.Equal((1, 4), await Kept("people-corrected"));

        // Given to another guest, it leaves.
        await (await c.Put(typo, Stay("Grace Hopper", 5, "+1 202 555 0100"))).Read<BookingDto>();
        Assert.Empty((await Contact(c, first)).OtherStays);
        Assert.Equal((2, 4), await Kept("people-corrected"));
    }

    [Fact]
    public async Task Nobody_is_kept_without_a_stay()
    {
        HttpClient c = api.As("people-gone");
        string h = await House(c), other = await House(c, "Villa");
        string b = await Book(c, h, Stay("Ada Lovelace", 4, Phone));
        await Book(c, other, Stay("Ada Lovelace", 5, Phone));
        await Book(c, h, Stay("Grace Hopper", 6, "+1 202 555 0100"));
        TenancyDto t = await (await c.Post(h + "/tenancies", new TenancyInput("Tenant One", new(2026, 8, 1), null, 900m, null, 1, null))).Read<TenancyDto>();
        Assert.Equal((3, 7), await Kept("people-gone"));
        await c.DeleteAsync(b);
        Assert.Equal((3, 5), await Kept("people-gone"));
        await c.DeleteAsync($"{h}/tenancies/{t.Id}");
        Assert.Equal((2, 4), await Kept("people-gone"));
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync(h)).StatusCode);
        Assert.Equal((1, 2), await Kept("people-gone"));
        await c.DeleteAsync(other);
        Assert.Equal((0, 0), await Kept("people-gone"));
    }

    [Fact]
    public async Task Saves_at_the_same_time_make_one_person()
    {
        HttpClient c = api.As("people-race");
        List<string> houses = [];
        for (int i = 0; i < 8; i++)
        {
            houses.Add(await House(c, "House " + i));
        }
        string[] stays = await Task.WhenAll(houses.Select(h => Book(c, h, Stay("Ada Lovelace", 4, Phone))));
        await Task.WhenAll(stays.Select((s, i) => i % 2 == 0
            ? c.Put(s, Stay("Ada Lovelace", 5, Phone))
            : c.Post(s + "/same-person", new SamePersonInput(Id(stays[0])))));
        Assert.Equal((1, 16), await Kept("people-race"));
        Assert.Equal(7, (await Contact(c, stays[0])).OtherStays.Count);
    }

    [Theory]
    [InlineData("José García", "garcia jose")]
    [InlineData("  O'Brien-Smith,  ANNA ", "anna obrien smith")]
    [InlineData("Μαρία Παπαδοπούλου", "μαρια παπαδοπουλου")]
    [InlineData(" . ", null)]
    public void Names_are_compared_by_their_words(string name, string? expected) => Assert.Equal(expected, PersonMarks.Name(name));
}
