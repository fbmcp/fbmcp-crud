// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;

namespace Fbmcp.Crud.Ai;

/// <summary>
/// Claude, at Anthropic. Whatever is asked leaves this installation, so whoever asks has to have the owner's agreement and
/// has to take names, contacts and codes out first.
/// </summary>
public sealed class CloudModel : ILanguageModel, IDisposable
{
    /// <summary>The model thinks before it answers, and that counts too. The question's own limit is for the answer alone.</summary>
    private const int Thinking = 8000;

    private readonly AnthropicClient _claude;
    private readonly IBudget _budget;

    /// <param name="http">Its timeout is how long one try may take.</param>
    /// <param name="key">Secret.</param>
    /// <param name="budget">What each question is paid from.</param>
    /// <param name="address">Where Claude is. It is given here, so no environment variable can send questions elsewhere.</param>
    public CloudModel(HttpClient http, string key, Uri address, IBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _budget = budget;
        // Not tried again here: each try can cost, so each has its own place in the budget.
        _claude = new AnthropicClient { MaxRetries = 0, HttpClient = http, ApiKey = key, AuthToken = null, BaseUrl = address.ToString().TrimEnd('/') };
    }

    public async Task<JsonElement> AskAsync(Question question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        Guid paid = await _budget.ReserveAsync(question.Model, Most(question), ct);
        Message answer;
        try
        {
            answer = await _claude.Messages.Create(new MessageCreateParams
            {
                Model = question.Model,
                MaxTokens = question.Tokens + Thinking,
                System = question.Rules,
                Messages = [new UserMessageParam { Content = question.About }],
                OutputConfig = new OutputConfig
                {
                    Effort = Effort.Low,
                    Format = new JsonOutputFormat { Schema = Allowed(question.Shape).ToDictionary(f => f.Key, f => JsonSerializer.SerializeToElement(f.Value)) },
                },
            }, ct);
        }
        catch (Exception e) when (e is AnthropicBadRequestException or AnthropicUnprocessableEntityException)
        {
            await _budget.SettleAsync(paid, 0, 0);
            // It refuses this one question; the next may be fine.
            throw new ModelAnswerException("The model's service refused the question.", e);
        }
        catch (Exception e) when (e is AnthropicException or HttpRequestException)
        {
            if (WroteNothing(e))
            {
                await _budget.SettleAsync(paid, 0, 0);
            }
            throw new ModelDownException("The model's service did not answer.", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new ModelAnswerException("The model did not answer in time.", e);
        }
        Usage used = answer.Usage;
        await _budget.SettleAsync(paid, used.InputTokens + (used.CacheCreationInputTokens ?? 0) + (used.CacheReadInputTokens ?? 0), used.OutputTokens);
        // Declined, cut off, or not in the shape: what is there may look whole and is not.
        string? stop = answer.StopReason?.Raw();
        return stop == "end_turn"
            ? Shapes.Read(answer.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text, question.Shape)
            : throw new ModelAnswerException($"The model stopped without an answer: {stop}.");
    }

    public void Dispose() => _claude.Dispose();

    /// <summary>The most a question can use. A token is more than two bytes of text.</summary>
    private static long Most(Question q) =>
        ((Encoding.UTF8.GetByteCount(q.Rules) + Encoding.UTF8.GetByteCount(q.About) + Encoding.UTF8.GetByteCount(q.Shape.ToJsonString())) / 2) + q.Tokens + Thinking;

    /// <summary>It answered with an error, or was never reached. After anything else it may have written, and that costs.</summary>
    private static bool WroteNothing(Exception? e) => e is AnthropicApiException
        || (e is HttpRequestException h ? h.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError
            : e?.InnerException is { } inner && WroteNothing(inner));

    /// <summary>Claude takes no upper limit on a list as a rule of the schema, so it is told in words. The caller still counts.</summary>
    private static JsonObject Allowed(JsonObject shape)
    {
        var copy = (JsonObject)shape.DeepClone();
        Walk(copy);
        return copy;

        static void Walk(JsonNode? node)
        {
            if (node is JsonObject o)
            {
                if (o["type"] is JsonValue t && t.TryGetValue(out string? kind) && kind == "array" && o["maxItems"] is { } most)
                {
                    o.Remove("maxItems");
                    o["description"] = string.Create(CultureInfo.InvariantCulture, $"At most {most.GetValue<int>()} entries.");
                }
                foreach (JsonNode? child in o.Select(f => f.Value).ToList())
                {
                    Walk(child);
                }
            }
            else if (node is JsonArray a)
            {
                foreach (JsonNode? child in a)
                {
                    Walk(child);
                }
            }
        }
    }
}
