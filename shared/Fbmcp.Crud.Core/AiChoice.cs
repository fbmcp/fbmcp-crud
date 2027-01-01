// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.Core;

/// <summary>Whether language models work with what guests write.</summary>
public enum AiMode
{
    /// <summary>No model reads anything.</summary>
    Off,

    /// <summary>The models on this installation's own servers.</summary>
    Local,
}

/// <summary>What an admin chose for the whole installation. Each service has one, in its own database.</summary>
public class AiChoice
{
    public const int OnlyId = 1;

    public int Id { get; set; } = OnlyId;

    public AiMode Mode { get; set; } = AiMode.Local;

    /// <summary>The admin's sign-in name; null: nobody changed it yet.</summary>
    public string? UpdatedBy { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }
}
