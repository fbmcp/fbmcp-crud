// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fbmcp.Crud.Ai;

/// <param name="Model">The name that the server knows the model by.</param>
/// <param name="Rules">What the model is told to do.</param>
/// <param name="About">What it is about. It can hold a stranger's words, so it never goes into the rules.</param>
/// <param name="Shape">The JSON schema of the answer, made with <see cref="Shapes.Of"/>.</param>
/// <param name="Tokens">How long the answer may be.</param>
public sealed record Question(string Model, string Rules, string About, JsonObject Shape, int Tokens);

/// <summary>One model that answers one question at a time. It keeps nothing between two questions.</summary>
public interface ILanguageModel
{
    /// <returns>The answer, with every field that the shape requires.</returns>
    /// <exception cref="ModelDownException">Nobody would get an answer now.</exception>
    /// <exception cref="ModelAnswerException">This question got no answer that can be used.</exception>
    Task<JsonElement> AskAsync(Question question, CancellationToken ct);
}

/// <summary>The model's server did not answer, so no other question would get an answer from it now either.</summary>
public sealed class ModelDownException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The model answered something that cannot be used.</summary>
public sealed class ModelAnswerException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Makes the shape of an answer.</summary>
public static class Shapes
{
    /// <summary>An object with exactly these fields.</summary>
    public static JsonObject Of(JsonObject fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray([.. fields.Select(f => JsonValue.Create(f.Key))]),
            ["properties"] = fields,
        };
    }

    public static JsonObject Text() => new() { ["type"] = "string" };

    /// <summary>Reads an answer, and checks that it has the fields it must have.</summary>
    internal static JsonElement Read(string? answer, JsonObject shape)
    {
        try
        {
            using JsonDocument d = JsonDocument.Parse(answer!);
            JsonElement a = d.RootElement;
            return shape["required"]!.AsArray().All(f => a.TryGetProperty(f!.GetValue<string>(), out _)) ? a.Clone() : throw new ModelAnswerException("The answer is not complete.");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentNullException)
        {
            throw new ModelAnswerException("The answer is not the JSON that was asked for.", e);
        }
    }
}
