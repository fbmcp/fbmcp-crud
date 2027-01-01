// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Fbmcp.Crud.RealEstate.Api.Reviews;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>The language model's server. A test says what it answers; it proves what is done with an answer, not that a model gives it.</summary>
internal sealed class StandInModel : HttpMessageHandler
{
    /// <summary>Every request, as (which kind, the text it was about).</summary>
    public List<(string Kind, string Text)> Asked { get; } = [];

    /// <summary>What a review is about: (subject, good, quote), and whether it is urgent.</summary>
    public Func<string, (string Language, bool Urgent, (string Topic, bool Good, string Quote)[] Topics)> Sort { get; set; } = _ => ("en", false, []);

    public Func<string, string> Reply { get; set; } = _ => "Thank you for your stay.";
    public Func<string, string> English { get; set; } = t => "English: " + t;

    /// <summary>Answers instead, when it returns something.</summary>
    public Func<string, HttpResponseMessage?>? Fail { get; set; }

    /// <summary>The key that came with the last request.</summary>
    public string? Key { get; private set; }

    /// <summary>Runs while the model thinks.</summary>
    public Func<string, Task>? During { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Key = request.Headers.Authorization?.Parameter;
        JsonNode body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
        string text = body["messages"]![1]!["content"]!.GetValue<string>()["<review>\n".Length..^"\n</review>".Length];
        JsonNode fields = body["response_format"]!["json_schema"]!["schema"]!["properties"]!;
        string kind = fields["topics"] is not null ? "sort" : fields["reply"] is not null ? "reply" : "english";
        lock (Asked)
        {
            Asked.Add((kind, text));
        }
        if (During is { } during)
        {
            await during(kind);
        }
        if (Fail?.Invoke(kind) is { } failed)
        {
            return failed;
        }
        var answer = new JsonObject();
        if (kind == "sort")
        {
            (string language, bool urgent, (string Topic, bool Good, string Quote)[] topics) = Sort(text);
            string[] offered = [.. fields["topics"]!["items"]!["properties"]!["topic"]!["enum"]!.AsArray().Select(t => t!.GetValue<string>())];
            answer["language"] = language;
            answer["urgent"] = urgent;
            answer["topics"] = new JsonArray([.. topics.Select(t => new JsonObject
            {
                ["quote"] = t.Quote,
                ["topic"] = offered.Contains(t.Topic) ? t.Topic : "other",
                ["suggested"] = offered.Contains(t.Topic) ? "" : t.Topic,
                ["opinion"] = t.Good ? "good" : "bad",
            })]);
        }
        else
        {
            answer[kind] = kind == "reply" ? Reply(text) : English(text);
        }
        var all = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = answer.ToJsonString() } }) };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(all.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}

internal static class ReviewWorkSteps
{
    /// <summary>One step of a server that sorts, or else of one that answers. False: neither has anything to do.</summary>
    public static async Task<bool> AnyAsync(this ReviewWork work, string sort = "http://sort.test", string reply = "http://reply.test") =>
        await work.NextAsync(new ModelServer(new Uri(sort), true), CancellationToken.None) || await work.NextAsync(new ModelServer(new Uri(reply), false), CancellationToken.None);
}
