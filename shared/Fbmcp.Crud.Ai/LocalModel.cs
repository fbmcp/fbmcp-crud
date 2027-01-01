// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fbmcp.Crud.Ai;

/// <summary>A small model on a server of our own: any with the OpenAI chat API, such as llama-server.</summary>
/// <param name="http">Its timeout is how long one answer may take.</param>
/// <param name="server">The address, with a slash at its end.</param>
/// <param name="key">Secret. What the server asks for before it answers; null: it answers everyone who reaches it.</param>
public sealed class LocalModel(HttpClient http, Uri server, string? key) : ILanguageModel
{
    public async Task<JsonElement> AskAsync(Question question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        var body = new JsonObject
        {
            ["model"] = question.Model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = question.Rules },
                new JsonObject { ["role"] = "user", ["content"] = question.About }),
            ["temperature"] = 0,
            ["seed"] = 1,
            ["max_tokens"] = question.Tokens,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "answer", ["strict"] = true, ["schema"] = question.Shape.DeepClone() },
            },
        };
        string answer;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(server, "v1/chat/completions")) { Content = JsonContent.Create(body) };
            if (key is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            using HttpResponseMessage r = await http.SendAsync(request, ct);
            answer = await r.Content.ReadAsStringAsync(ct);
            if (!r.IsSuccessStatusCode)
            {
                string why = $"The model server answered {(int)r.StatusCode}.";
                // It refuses this one text, for example because it is too long; the next may be fine.
                throw r.StatusCode == HttpStatusCode.BadRequest ? new ModelAnswerException(why) : new ModelDownException(why);
            }
        }
        catch (HttpRequestException e)
        {
            throw new ModelDownException("The model server could not be reached.", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            // One long text can take too long while the server is fine.
            throw new ModelAnswerException("The model did not answer in time.", e);
        }
        return Shapes.Read(Content(answer), question.Shape);
    }

    private static string? Content(string answer)
    {
        try
        {
            using JsonDocument d = JsonDocument.Parse(answer);
            return d.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new ModelAnswerException("The answer is not the JSON that was asked for.", e);
        }
    }
}
