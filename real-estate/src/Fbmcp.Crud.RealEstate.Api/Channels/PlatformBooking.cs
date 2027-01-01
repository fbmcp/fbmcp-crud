// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>One version of a platform's booking, as Channex passes it on.</summary>
internal sealed record PlatformBooking(
    string RevisionId, string BookingId, DateTimeOffset MadeAt, bool Cancelled, string Source, string? ReservationCode,
    DateOnly CheckIn, DateOnly CheckOut, string? GuestName, string? Email, string? Phone, int? Guests,
    decimal Gross, decimal Fees, string? Currency, string? Notes)
{
    private const decimal MaxMoney = 99_999_999_999m;

    public BookingChannel Channel => Source.Replace(".", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant() switch
    {
        "AIRBNB" => BookingChannel.Airbnb,
        "BOOKINGCOM" or "BOOKING" => BookingChannel.Booking,
        "VRBO" or "HOMEAWAY" or "VRBOHOMEAWAY" => BookingChannel.Vrbo,
        _ => BookingChannel.Other,
    };

    /// <summary>The version's own id and the property it is for. Null when it does not even have these.</summary>
    public static (string Revision, string? Property)? Ids(JsonElement item) =>
        Text(item, "id") is { } id && item.TryGetProperty("attributes", out JsonElement a) && a.ValueKind == JsonValueKind.Object
            ? (id, Text(a, "property_id"))
            : null;

    /// <summary>The booking and the time of a version that cannot be read as a whole, when at least these can.</summary>
    public static (string Booking, DateTimeOffset MadeAt)? Version(JsonElement item)
    {
        JsonElement a = item.GetProperty("attributes");
        return Text(a, "booking_id") is { } booking && Time(a) is { } at ? (booking, at) : null;
    }

    /// <exception cref="FormatException">Something that a booking cannot do without is missing or unreadable.</exception>
    public static PlatformBooking Read(JsonElement item)
    {
        JsonElement a = item.GetProperty("attributes");
        DateOnly checkIn = Day(a, "arrival_date");
        DateOnly checkOut = Day(a, "departure_date");
        if (checkOut <= checkIn)
        {
            throw new FormatException("It ends before it starts.");
        }
        string? status = Text(a, "status");
        if (status is not ("new" or "modified" or "cancelled"))
        {
            throw new FormatException($"Its status is \"{status}\".");
        }
        string source = Cut(Text(a, "ota_name"), 100) ?? "Channex";
        (decimal gross, decimal fees) = Money(source, Amount(a, "amount"), Amount(a, "ota_commission"));
        JsonElement guest = Object(a, "customer");
        JsonElement people = Object(a, "occupancy");
        int guests = Count(people, "adults") + Count(people, "children") + Count(people, "infants");
        return new PlatformBooking(
            Text(item, "id")!,
            Text(a, "booking_id") ?? throw new FormatException("It has no booking id."),
            Time(a) ?? throw new FormatException("It has no time."),
            status == "cancelled",
            source,
            Cut(Text(a, "ota_reservation_code") ?? Text(a, "unique_id"), 100),
            checkIn, checkOut,
            Cut($"{Text(guest, "name")} {Text(guest, "surname")}".Trim(), 200),
            Known(Cut(Text(guest, "mail"), 254)),
            Known(Cut(Text(guest, "phone"), 64)),
            guests > 0 ? guests : null,
            gross, fees,
            Text(a, "currency") is { Length: 3 } c ? c.ToUpperInvariant() : null,
            Cut(Text(a, "notes"), 4000));
    }

    /// <summary>
    /// What the guest paid and what the platform keeps. Airbnb's amount is the payout, so its fee is already off;
    /// the others give the guest's price, with the fee still in it.
    /// </summary>
    internal static (decimal Gross, decimal Fees) Money(string source, decimal amount, decimal commission) =>
        string.Equals(source, "Airbnb", StringComparison.OrdinalIgnoreCase)
            ? (amount + commission, commission)
            : (amount, Math.Min(commission, amount));

    internal static JsonElement Object(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Object ? v : default;

    /// <summary>The id of what an entry belongs to, such as its property or booking.</summary>
    internal static string? Related(JsonElement item, string name) =>
        Text(Object(Object(Object(item, "relationships"), name), "data"), "id") ?? Text(Object(item, "attributes"), name + "_id");

    internal static string? Text(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out JsonElement v))
        {
            return null;
        }
        // PostgreSQL text cannot hold a zero character.
        string? s = v.ValueKind == JsonValueKind.String ? v.GetString()?.Replace("\0", "", StringComparison.Ordinal).Trim() : null;
        return string.IsNullOrEmpty(s) ? null : s;
    }

    /// <summary>Channex puts stars in place of a contact detail that it no longer gives.</summary>
    private static string? Known(string? contact) => contact?.Contains('*', StringComparison.Ordinal) == true ? null : contact;

    internal static string? Cut(string? s, int length) => string.IsNullOrEmpty(s) ? null : s.Length <= length ? s : s[..length];

    internal static DateTimeOffset? Time(JsonElement a) =>
        DateTimeOffset.TryParse(Text(a, "inserted_at"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at) ? at : null;

    private static DateOnly Day(JsonElement a, string name) =>
        DateOnly.TryParseExact(Text(a, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d)
            ? d
            : throw new FormatException($"Its {name.Replace('_', ' ')} cannot be read.");

    private static decimal Amount(JsonElement a, string name)
    {
        if (!a.TryGetProperty(name, out JsonElement v) || v.ValueKind == JsonValueKind.Null)
        {
            return 0m;
        }
        string raw = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
        return decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d) && Math.Abs(d) <= MaxMoney
            ? Math.Max(0m, d)
            : throw new FormatException($"Its {name.Replace('_', ' ')} cannot be read.");
    }

    internal static int Count(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetInt32(out int n) && n is > 0 and < 1000 ? n : 0;
}
