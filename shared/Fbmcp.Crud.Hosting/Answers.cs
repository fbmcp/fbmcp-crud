// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Diagnostics.CodeAnalysis;
using Fbmcp.Crud.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.Hosting;

/// <summary>Turns what a use case gives back into an HTTP answer.</summary>
public static class Answers
{
    /// <summary>200 with the result.</summary>
    public static Answer<Ok<T>> Ok<T>(this Outcome<T> outcome) => new(outcome.Failure, outcome.Checks, outcome.Reason,
        outcome.Failure == Failure.None ? TypedResults.Ok(outcome.Value) : null);

    /// <summary>201 with the result and its address.</summary>
    public static Answer<Created<T>> Created<T>(this Outcome<T> outcome, Func<T, string> address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new(outcome.Failure, outcome.Checks, outcome.Reason,
            outcome.Failure == Failure.None ? TypedResults.Created(address(outcome.Value!), outcome.Value) : null);
    }

    /// <summary>204.</summary>
    public static Answer<NoContent> NoContent(this Outcome<Done> outcome) => new(outcome.Failure, outcome.Checks, outcome.Reason,
        outcome.Failure == Failure.None ? TypedResults.NoContent() : null);

    /// <summary>400 with an <c>errors</c> map, the shape daph shows next to each field.</summary>
    public static ValidationProblem Problem(this Checks checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return TypedResults.ValidationProblem(checks.Errors);
    }
}

/// <summary>
/// An answer that becomes whichever of the documented ones an endpoint declares. A failure that the endpoint does not
/// declare is a mistake in the code, so it is thrown.
/// </summary>
[SuppressMessage("Usage", "CA2225", Justification = "The endpoints declare what it becomes.")]
public readonly struct Answer<TOk>(Failure failure, Checks? checks, string? reason, TOk? ok)
    where TOk : class, IResult
{
    private readonly Failure _failure = failure;
    private readonly Checks? _checks = checks;
    private readonly string? _reason = reason;
    private readonly TOk? _ok = ok;

    private ValidationProblem Invalid => _checks!.Problem();

    private Conflict<string> Refused => TypedResults.Conflict(_reason);

    private ProblemHttpResult Unavailable => TypedResults.Problem(_reason, statusCode: StatusCodes.Status503ServiceUnavailable);

    private InvalidOperationException Undeclared => new($"The endpoint does not declare the answer {_failure}.");

    public static implicit operator Results<TOk, NotFound>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Missing => TypedResults.NotFound(),
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, ValidationProblem>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Invalid => a.Invalid,
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, ProblemHttpResult>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Unavailable => a.Unavailable,
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, ValidationProblem, NotFound>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Invalid => a.Invalid,
        Failure.Missing => TypedResults.NotFound(),
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, ValidationProblem, Conflict<string>>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Invalid => a.Invalid,
        Failure.Refused => a.Refused,
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, ValidationProblem, ProblemHttpResult>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Invalid => a.Invalid,
        Failure.Unavailable => a.Unavailable,
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, NotFound, Conflict<string>>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Missing => TypedResults.NotFound(),
        Failure.Refused => a.Refused,
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, NotFound, ProblemHttpResult>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Missing => TypedResults.NotFound(),
        Failure.Unavailable => a.Unavailable,
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, ValidationProblem, NotFound, Conflict<string>>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Invalid => a.Invalid,
        Failure.Missing => TypedResults.NotFound(),
        Failure.Refused => a.Refused,
        _ => throw a.Undeclared,
    };

    public static implicit operator Results<TOk, ValidationProblem, NotFound, Conflict<string>, ProblemHttpResult>(Answer<TOk> a) => a._failure switch
    {
        Failure.None => a._ok!,
        Failure.Invalid => a.Invalid,
        Failure.Missing => TypedResults.NotFound(),
        Failure.Refused => a.Refused,
        Failure.Unavailable => a.Unavailable,
        _ => throw a.Undeclared,
    };
}
