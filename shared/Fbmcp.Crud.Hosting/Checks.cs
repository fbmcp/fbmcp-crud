// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.Hosting;

/// <summary>
/// Collects what is wrong with a request body, field by field, and turns it into one 400 answer
/// (<c>application/problem+json</c> with an <c>errors</c> map), the shape daph shows next to each field.
/// </summary>
public sealed class Checks
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool Ok => _errors.Count == 0;

    public Checks Required(string field, string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Add(field, "Required.");
        }
        return MaxLength(field, value, maxLength);
    }

    public Checks MaxLength(string field, string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? Add(field, $"At most {maxLength} characters.") : this;

    public Checks Range(string field, decimal? value, decimal min, decimal max) =>
        value is { } v && (v < min || v > max) ? Add(field, $"Between {min} and {max}.") : this;

    public Checks Range(string field, int? value, int min, int max) =>
        value is { } v && (v < min || v > max) ? Add(field, $"Between {min} and {max}.") : this;

    public Checks Defined<TEnum>(string field, TEnum value)
        where TEnum : struct, Enum =>
        Enum.IsDefined(value) ? this : Add(field, "Unknown value.");

    public Checks That(bool ok, string field, string message) => ok ? this : Add(field, message);

    public Checks Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out List<string>? list))
        {
            _errors[field] = list = [];
        }
        list.Add(message);
        return this;
    }

    public ValidationProblem Problem() =>
        TypedResults.ValidationProblem(_errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal));
}
