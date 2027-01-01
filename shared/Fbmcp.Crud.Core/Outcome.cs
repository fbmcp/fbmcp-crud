// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.Core;

/// <summary>Why a use case gave no result.</summary>
public enum Failure
{
    None,

    /// <summary>The input is wrong, field by field.</summary>
    Invalid,

    /// <summary>There is no such record, or it belongs to someone else: the caller cannot tell which.</summary>
    Missing,

    /// <summary>It does not fit what is there now.</summary>
    Refused,

    /// <summary>Another service that is needed does not answer.</summary>
    Unavailable,
}

/// <summary>What a use case gives back: its result, or why there is none.</summary>
public readonly struct Outcome<T>
{
    private Outcome(T? value, Failure failure, Checks? checks, string? reason)
    {
        Value = value;
        Failure = failure;
        Checks = checks;
        Reason = reason;
    }

    public Failure Failure { get; }

    /// <summary>The result, when nothing failed.</summary>
    public T? Value { get; }

    /// <summary>What is wrong with the input, when it is <see cref="Failure.Invalid"/>.</summary>
    public Checks? Checks { get; }

    /// <summary>What to tell the user, when it is refused or unavailable.</summary>
    public string? Reason { get; }

    public static implicit operator Outcome<T>(T value) => new(value, Failure.None, null, null);

    public static implicit operator Outcome<T>(Checks checks) => new(default, Failure.Invalid, checks, null);

    public static implicit operator Outcome<T>(Failed failed) => new(default, failed.Failure, null, failed.Reason);
}

/// <summary>A failure, of whatever the use case would have given back.</summary>
public readonly record struct Failed(Failure Failure, string? Reason);

/// <summary>The result of a use case that has nothing to give back.</summary>
public readonly record struct Done;

/// <summary>The ways a use case ends without a value of its own.</summary>
public static class Outcome
{
    public static readonly Done Done;

    public static readonly Failed Missing = new(Failure.Missing, null);

    public static Failed Refused(string reason) => new(Failure.Refused, reason);

    public static Failed Unavailable(string reason) => new(Failure.Unavailable, reason);
}
