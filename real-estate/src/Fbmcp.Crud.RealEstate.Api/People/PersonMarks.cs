// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>Writes names, phones and emails so that two spellings of the same one are equal. Null: nobody can be recognised by it.</summary>
internal static partial class PersonMarks
{
    /// <summary>Digits after the country's "+". A number without its country code could be anyone's.</summary>
    public static string? Phone(string? phone)
    {
        if (phone is null || phone.Contains('*', StringComparison.Ordinal))
        {
            return null;
        }
        string p = phone.Replace("(0)", "", StringComparison.Ordinal).Trim();
        string digits = string.Concat(p.Where(char.IsAsciiDigit));
        if (p.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }
        else if (!p.StartsWith('+'))
        {
            return null;
        }
        return PhoneShape().IsMatch(p) && digits.Length is >= 8 and <= 15 && digits[0] != '0' ? "+" + digits : null;
    }

    public static string? Email(string? email) =>
        email?.Trim() is { Length: <= 254 } e && EmailShape().IsMatch(e) ? e.ToLowerInvariant() : null;

    /// <summary>The name's words, in one order and without accents: "José García" is "garcia jose".</summary>
    public static string? Name(string? name)
    {
        var plain = new StringBuilder();
        foreach (char c in (name ?? "").Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
            {
                plain.Append(char.ToLowerInvariant(c));
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && c is not ('\'' or '’'))
            {
                plain.Append(' ');
            }
        }
        string words = string.Join(' ', plain.ToString().Normalize(NormalizationForm.FormC)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return words.Length == 0 ? null : words.Length <= 254 ? words : words[..254];
    }

    /// <summary>Whether two names, as <see cref="Name"/> writes them, can be one person's: one has all the words of the other.</summary>
    public static bool Agree(string a, string b)
    {
        string[] x = a.Split(' '), y = b.Split(' ');
        return x.All(y.Contains) || y.All(x.Contains);
    }

    /// <summary>The marks of a stay, without the stay and the person they belong to.</summary>
    public static List<PersonMark> Of(IStay s, OwnerKey key) =>
        s.ForgottenAt is not null ? [] : [.. new (PersonMarkKind Kind, string? Value)[]
            {
                (PersonMarkKind.Name, Name(s.PersonName)), (PersonMarkKind.Phone, Phone(s.Phone)), (PersonMarkKind.Email, Email(s.OwnEmail)),
            }
            .Where(m => m.Value is not null).Select(m => new PersonMark
            {
                Kind = m.Kind,
                Fingerprint = Fingerprint(key, m.Kind, m.Value!),
                Name = m.Kind == PersonMarkKind.Name ? m.Value : null,
            })];

    private static string Fingerprint(OwnerKey key, PersonMarkKind kind, string value) => key.Fingerprint($"person {kind}", value);

    /// <summary>
    /// For marks from before there were fingerprints: makes theirs, and keeps the readable text of names only, which is
    /// encrypted next.
    /// </summary>
    public static async Task SealAsync(RealEstateDbContext db, RowSealer sealer)
    {
        while (await db.Database.SqlQuery<OldMark>($"SELECT id, owner_id, kind, name FROM person_marks WHERE fingerprint = '' LIMIT 1000").ToListAsync() is { Count: > 0 } old)
        {
            string[] made = new string[old.Count];
            for (int i = 0; i < old.Count; i++)
            {
                made[i] = Fingerprint(await sealer.KeyAsync(db, old[i].OwnerId, CancellationToken.None), Enum.Parse<PersonMarkKind>(old[i].Kind), old[i].Name);
            }
            Guid[] ids = [.. old.Select(o => o.Id)];
            await db.Database.ExecuteSqlAsync($"""
                UPDATE person_marks m SET fingerprint = v.made, name = CASE WHEN m.kind = 'Name' THEN m.name END
                FROM unnest({ids}, {made}) AS v(id, made) WHERE m.id = v.id
                """);
        }
    }

    private sealed record OldMark(Guid Id, string OwnerId, string Kind, string Name);

    public static Checks Contact(this Checks checks, StayContactInput? c) => checks
        .MaxLength("contact.email", c?.Email, 254)
        .MaxLength("contact.phone", c?.Phone, 64)
        .That(string.IsNullOrWhiteSpace(c?.Email) || Email(c.Email) is not null, "contact.email", "Not an email address.")
        .That(string.IsNullOrWhiteSpace(c?.Phone) || Phone(c.Phone) is not null, "contact.phone", "Start with the country code, such as +44 or +30.");

    public static string? Given(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^[+\d][\d\s().\-/]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneShape();

    [GeneratedRegex(@"^[^\s@*]+@[^\s@*]+\.[^\s@*]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailShape();
}
