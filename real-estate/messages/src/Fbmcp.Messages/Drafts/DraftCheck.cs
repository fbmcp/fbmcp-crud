// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace Fbmcp.Messages.Drafts;

/// <summary>What the owner should look at before sending a draft.</summary>
public enum DraftWarning
{
    /// <summary>It speaks about money.</summary>
    Money,

    /// <summary>It speaks about cancelling.</summary>
    Cancelling,

    /// <summary>It gives out a code or a password, or speaks about one.</summary>
    Code,

    /// <summary>It has a number that is in none of the facts, nor in what the guest wrote.</summary>
    Number,
}

/// <summary>Checks what the model wrote, with rules that no message can talk it out of.</summary>
internal static partial class DraftCheck
{
    public const int MaxLength = 1500;

    /// <summary>Whether it may be shown at all.</summary>
    /// <param name="known">The facts it was written from.</param>
    public static bool Usable(string draft, string known)
    {
        string digits = Digits(known);
        return draft.Length is > 0 and <= MaxLength && OneScript(draft)
               && Address().Matches(draft).All(m => known.Contains(m.Value.TrimEnd('.', ',', ')', '!', '?', ';', ':', '/'), StringComparison.OrdinalIgnoreCase))
               && Phone().Matches(Date().Replace(draft, " ")).All(m => digits.Contains(Digits(m.Value), StringComparison.Ordinal));
    }

    /// <param name="english">The draft in English.</param>
    /// <param name="known">The facts it was written from, the stay, and what the guest wrote.</param>
    public static List<DraftWarning> Warnings(string draft, string english, string known)
    {
        var all = new List<DraftWarning>();
        if (Money().IsMatch(english) || Money().IsMatch(draft))
        {
            all.Add(DraftWarning.Money);
        }
        if (english.Contains("cancel", StringComparison.OrdinalIgnoreCase))
        {
            all.Add(DraftWarning.Cancelling);
        }
        if (Code().IsMatch(english))
        {
            all.Add(DraftWarning.Code);
        }
        HashSet<string> numbers = [.. Number().Matches(known).Select(m => m.Value.TrimStart('0'))];
        if (Number().Matches(draft).Any(m => !numbers.Contains(m.Value.TrimStart('0'))))
        {
            all.Add(DraftWarning.Number);
        }
        return all;
    }

    /// <summary>Whether it is written in one script besides Latin. A small model sometimes puts an Arabic or Hebrew word into a Greek text.</summary>
    private static bool OneScript(string draft) => draft.Where(char.IsLetter).Select(c => c switch
    {
        < '\u0370' or (>= '\u1E00' and < '\u1F00') => 0, // Latin
        < '\u0400' or (>= '\u1F00' and < '\u2000') => 1, // Greek
        < '\u0530' => 2, // Cyrillic
        >= '\u0590' and < '\u0600' => 3, // Hebrew
        >= '\u0600' and < '\u0780' => 4, // Arabic
        >= '\u2E80' => 5, // Chinese, Japanese and Korean, which mix
        _ => 6,
    }).Where(s => s != 0).Distinct().Count() <= 1;

    private static string Digits(string s) => string.Concat(s.Where(char.IsDigit));

    [GeneratedRegex(@"https?:\S*|www\.\S+|\S+@\S+|\b[\w-]+(?:\.[\w-]+)*\.(?:com|net|org|info|io|co|gr|eu|uk|de|fr|it|es|ru|me|app|link|site|online|xyz|ly)\b\S*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    [GeneratedRegex(@"\+?\d(?:[\s().-]{0,2}\d){6,}", RegexOptions.CultureInvariant)]
    private static partial Regex Phone();

    [GeneratedRegex(@"\b\d{1,2}[./-]\d{1,2}[./-]\d{4}\b|\b\d{4}-\d{2}-\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Date();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"[€$£]|\b(?:refund\w*|discount\w*|reimburse\w*|compensat\w*|money|payment|pay|euros?|dollars?|pounds?|dirhams?|free of charge|stay (?:is|for) free)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Money();

    [GeneratedRegex(@"\b(?:codes?|passwords?|pin)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}
