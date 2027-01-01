// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json.Nodes;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>A house as Channex wants it.</summary>
internal static class ChannelHouse
{
    /// <summary>Channex keeps 500 days, from today on.</summary>
    public const int Days = 500;

    private static readonly Dictionary<string, string> Countries = ReadCountries();

    /// <summary>Which details the platforms need and the house does not have.</summary>
    public static Checks Missing(House h)
    {
        var checks = new Checks();
        checks.That(!h.Archived, "archived", "An archived house cannot be on the platforms.")
            .That(h.RentalMode == RentalMode.ShortLet, "rentalMode", "Only a house let by the night can be on the platforms.")
            .That(h.NightlyRate > 0m, "nightlyRate", "Give the usual price of a night.")
            .That(h.MaxGuests is not null, "maxGuests", "Say how many guests fit.")
            .That(h.TimeZone is not null, "timeZone", "Give the time zone.")
            .That(h.ContactEmail is not null, "contactEmail", "Give an email the platforms can use.")
            .That(h.ContactPhone?.Text is { Length: <= 32 }, "contactPhone", "Give a phone number of at most 32 characters.")
            .That(h.Address.Length is > 0 and <= 255, "address", "Give the street address, at most 255 characters.")
            .That(h.City is not null, "city", "Give the city.")
            .That(CountryCode(h.Country) is not null, "country", "Give the country by its English name or its two-letter code.");
        return checks;
    }

    /// <summary>The two-letter code of a country, given as that code or by its English name.</summary>
    public static string? CountryCode(string? country) =>
        country is null ? null : Countries.GetValueOrDefault(country.Trim());

    /// <summary>The first night that can still be sold. At Channex a day ends at 02:00 of the house's own time.</summary>
    public static DateOnly Today(House h, DateTimeOffset now)
    {
        TimeZoneInfo zone = h.TimeZone is { } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? z) ? z : TimeZoneInfo.Utc;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).AddHours(-2).DateTime);
    }

    public static JsonObject Property(House h) => new()
    {
        ["title"] = h.Name,
        ["currency"] = h.Currency,
        // Without a rental type Channex bills the house as a hotel.
        ["property_type"] = h.Type switch
        {
            PropertyType.Flat => "apartment",
            PropertyType.Villa => "villa",
            _ => "holiday_home",
        },
        ["timezone"] = h.TimeZone,
        ["email"] = h.ContactEmail?.Text,
        ["phone"] = h.ContactPhone?.Text,
        ["address"] = h.Address,
        ["city"] = h.City,
        ["country"] = CountryCode(h.Country),
        ["zip_code"] = h.Postcode.Length > 0 ? h.Postcode : null,
        ["latitude"] = h.Latitude?.ToString("0.#######", CultureInfo.InvariantCulture),
        ["longitude"] = h.Longitude?.ToString("0.#######", CultureInfo.InvariantCulture),
        ["settings"] = new JsonObject
        {
            ["min_stay_type"] = "arrival",
            // A changed or cancelled booking frees its nights only after this side has worked out what is free.
            ["allow_availability_autoupdate_on_modification"] = false,
            ["allow_availability_autoupdate_on_cancellation"] = false,
            ["state_length"] = Days,
        },
    };

    public static JsonObject RoomType(House h, string property) => new()
    {
        ["property_id"] = property,
        ["title"] = h.Name,
        ["count_of_rooms"] = 1,
        ["occ_adults"] = h.MaxGuests,
        ["occ_children"] = 0,
        ["occ_infants"] = 0,
        ["default_occupancy"] = h.MaxGuests,
        ["room_kind"] = "room",
    };

    public static JsonObject RatePlan(House h, string property, string room) => new()
    {
        ["title"] = "Standard",
        ["property_id"] = property,
        ["room_type_id"] = room,
        ["currency"] = h.Currency,
        ["sell_mode"] = "per_room",
        ["rate_mode"] = "manual",
        ["options"] = new JsonArray(new JsonObject { ["occupancy"] = h.MaxGuests, ["is_primary"] = true, ["rate"] = 0 }),
    };

    private static Dictionary<string, string> ReadCountries()
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (CultureInfo c in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            var r = new RegionInfo(c.Name);
            if (r.TwoLetterISORegionName is { Length: 2 } code && code.All(char.IsAsciiLetterUpper))
            {
                all[code] = code;
                all[r.EnglishName] = code;
            }
        }
        all["UK"] = all["Great Britain"] = all["England"] = all["Scotland"] = all["Wales"] = "GB";
        all["UAE"] = all["Emirates"] = "AE";
        all["USA"] = all["United States of America"] = "US";
        return all;
    }
}
