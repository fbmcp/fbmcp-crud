// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fbmcp.Crud.Ai;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>What goes to Claude, and what is made of each way it can answer. Anthropic itself is a stand-in.</summary>
public sealed class CloudModelTests
{
    private static readonly Question Ask = new("claude-test", "The rules.", "A guest's words.", Shapes.Of(new JsonObject
    {
        ["topics"] = new JsonObject { ["type"] = "array", ["maxItems"] = 10, ["items"] = Shapes.Of(new JsonObject { ["maxItems"] = Shapes.Text() }) },
    }), 800);

    [Fact]
    public async Task A_question_goes_out_with_its_shape_and_the_answer_comes_back()
    {
        string before = Ask.Shape.ToJsonString();
        var claude = new Claude(_ => Answer("end_turn", """{"topics":[{"maxItems":"a"}]}"""));

        JsonElement a = await claude.Model().AskAsync(Ask, default);

        Assert.Equal("a", a.GetProperty("topics")[0].GetProperty("maxItems").GetString());
        (HttpRequestMessage request, JsonNode body) = Assert.Single(claude.Asked);
        Assert.Equal("https://claude.test/v1/messages", request.RequestUri!.ToString());
        Assert.Equal("Bearer a-key", request.Headers.Authorization!.ToString());
        Assert.Equal("claude-test", body["model"]!.GetValue<string>());
        Assert.Equal("The rules.", body["system"]!.GetValue<string>());
        Assert.Equal("A guest's words.", Assert.Single(body["messages"]!.AsArray())!["content"]!.GetValue<string>());
        Assert.Equal(8800, body["max_tokens"]!.GetValue<int>());
        Assert.Equal("low", body["output_config"]!["effort"]!.GetValue<string>());
        // Claude refuses these.
        Assert.All(["temperature", "seed", "thinking", "tools"], f => Assert.Null(body[f]));

        JsonNode format = body["output_config"]!["format"]!, topics = format["schema"]!["properties"]!["topics"]!;
        Assert.Equal("json_schema", format["type"]!.GetValue<string>());
        Assert.False(format["schema"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Null(topics["maxItems"]);
        Assert.Equal("At most 10 entries.", topics["description"]!.GetValue<string>());
        // A field that is only named so stays, and the caller's shape is left alone.
        Assert.NotNull(topics["items"]!["properties"]!["maxItems"]);
        Assert.Equal(before, Ask.Shape.ToJsonString());
    }

    [Theory]
    [InlineData("refusal")]
    [InlineData("max_tokens")]
    [InlineData("schema_enforcement_failed")]
    [InlineData("something_new")]
    public async Task An_answer_that_did_not_end_by_itself_is_never_used(string stop)
    {
        var claude = new Claude(_ => Answer(stop, """{"topics":[]}"""));
        await Assert.ThrowsAsync<ModelAnswerException>(() => claude.Model().AskAsync(Ask, default));
    }

    [Theory]
    [InlineData("""{"other":1}""")]
    [InlineData("[]")]
    [InlineData("no JSON")]
    [InlineData(null)]
    public async Task An_answer_without_its_fields_is_never_used(string? text)
    {
        var claude = new Claude(_ => Answer("end_turn", text));
        await Assert.ThrowsAsync<ModelAnswerException>(() => claude.Model().AskAsync(Ask, default));
    }

    [Theory]
    [InlineData(400, typeof(ModelAnswerException))]
    [InlineData(401, typeof(ModelDownException))]
    [InlineData(403, typeof(ModelDownException))]
    [InlineData(404, typeof(ModelDownException))]
    [InlineData(429, typeof(ModelDownException))]
    [InlineData(500, typeof(ModelDownException))]
    [InlineData(529, typeof(ModelDownException))]
    public async Task An_error_stops_only_what_it_is_about(int status, Type expected)
    {
        var claude = new Claude(_ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Headers = { { "retry-after-ms", "1" } },
            Content = new StringContent("""{"type":"error","error":{"type":"some_error","message":"No."}}""", Encoding.UTF8, "application/json"),
        });
        Exception e = await Assert.ThrowsAsync(expected, () => claude.Model().AskAsync(Ask, default));
        Assert.DoesNotContain("guest", e.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("a-key", e.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nobody_there_too_slow_and_stopped_are_told_apart()
    {
        await Assert.ThrowsAsync<ModelDownException>(() => new Claude(_ => throw new HttpRequestException("Nobody is there.")).Model().AskAsync(Ask, default));
        await Assert.ThrowsAsync<ModelAnswerException>(() => new Claude(_ => throw new TaskCanceledException("Too slow.")).Model().AskAsync(Ask, default));
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new Claude(_ => Answer("end_turn", "{}")).Model().AskAsync(Ask, stopped.Token));
    }

    private static HttpResponseMessage Answer(string stop, string? text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(new JsonObject
        {
            ["id"] = "msg_1",
            ["type"] = "message",
            ["role"] = "assistant",
            ["model"] = "claude-test",
            ["content"] = new JsonArray([
                new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "s" },
                .. text is null ? Array.Empty<JsonNode>() : [new JsonObject { ["type"] = "text", ["text"] = text }],
            ]),
            ["stop_reason"] = stop,
            ["stop_sequence"] = null,
            ["usage"] = new JsonObject { ["input_tokens"] = 1, ["output_tokens"] = 1 },
        }.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task What_a_question_used_is_counted_whatever_became_of_it()
    {
        static HttpResponseMessage Error(int status) => new((HttpStatusCode)status)
        {
            Content = new StringContent("""{"type":"error","error":{"type":"some_error","message":"No."}}""", Encoding.UTF8, "application/json"),
        };
        (Func<HttpRequestMessage, HttpResponseMessage> Answer, (long, long)? Settled)[] cases =
        [
            (_ => Answer("end_turn", """{"topics":[]}"""), (1, 1)),
            // Of no use, and paid all the same.
            (_ => Answer("refusal", null), (1, 1)),
            (_ => Error(400), (0, 0)),
            (_ => Error(529), (0, 0)),
            (_ => throw new HttpRequestException(HttpRequestError.ConnectionError), (0, 0)),
            // It may have written an answer that never arrived: what was set aside stays counted.
            (_ => throw new HttpRequestException(HttpRequestError.ResponseEnded), null),
            (_ => throw new TaskCanceledException("Too slow."), null),
        ];
        foreach ((Func<HttpRequestMessage, HttpResponseMessage> answer, (long, long)? settled) in cases)
        {
            var claude = new Claude(answer);
            await Record.ExceptionAsync(() => claude.Model().AskAsync(Ask, default));
            Assert.Single(claude.Asked);
            Assert.InRange(Assert.Single(claude.Budget.Reserved), 8801, 9200);
            Assert.Equal(settled, claude.Budget.Settled);
        }
    }

    [Fact]
    public async Task Without_a_budget_nothing_is_asked()
    {
        var claude = new Claude(_ => Answer("end_turn", "{}")) { Budget = new Purse { Empty = true } };
        await Assert.ThrowsAsync<ModelDownException>(() => claude.Model().AskAsync(Ask, default));
        Assert.Empty(claude.Asked);
    }

    [Fact]
    public async Task The_budget_is_the_one_of_the_installation()
    {
        var id = Guid.NewGuid();
        var calls = new List<string>();
        Func<int, HttpResponseMessage> answer = _ => throw new HttpRequestException("Nobody is there.");
        using var http = new HttpClient(new Replies(async r =>
        {
            calls.Add($"{r.RequestUri!.AbsolutePath} {await r.Content!.ReadAsStringAsync()}");
            return answer(calls.Count);
        }))
        { BaseAddress = new Uri("http://fbmcp-c.test") };
        var budget = new InstallationBudget(http, "guest-reviews");
        static HttpResponseMessage Said(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        await Assert.ThrowsAsync<ModelDownException>(() => budget.ReserveAsync("m", 10, default));
        answer = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        await Assert.ThrowsAsync<ModelDownException>(() => budget.ReserveAsync("m", 10, default));
        answer = _ => Said("""{"id":null,"reached":"month","userToday":0}""");
        await Assert.ThrowsAsync<ModelDownException>(() => budget.ReserveAsync("m", 10, default));
        answer = _ => Said($$"""{"id":"{{id}}","reached":null,"userToday":0}""");
        Assert.Equal(id, await budget.ReserveAsync("m", 10, default));
        Assert.Equal("/internal/v1/assistant-usage/reservations {\"userId\":\"guest-reviews\",\"userName\":\"guest-reviews\",\"model\":\"m\",\"tokens\":10,\"dailyTokens\":0}", calls[^1]);

        // The first try gets lost.
        calls.Clear();
        answer = n => n == 1 ? throw new HttpRequestException("Lost.") : new HttpResponseMessage(HttpStatusCode.NoContent);
        await budget.SettleAsync(id, 7, 3);
        Assert.Equal(2, calls.Count);
        Assert.Equal($"/internal/v1/assistant-usage/reservations/{id} {{}}".Replace(" {}", "/settle {\"inputTokens\":7,\"outputTokens\":3}", StringComparison.Ordinal), calls[^1]);
    }

    private sealed class Replies(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }

    /// <summary>A budget that remembers what was taken from it.</summary>
    private sealed class Purse : IBudget
    {
        public bool Empty { get; init; }
        public List<long> Reserved { get; } = [];
        public (long, long)? Settled { get; private set; }

        public Task<Guid> ReserveAsync(string model, long tokens, CancellationToken ct)
        {
            if (Empty)
            {
                throw new ModelDownException("Nothing is left.");
            }
            Reserved.Add(tokens);
            return Task.FromResult(Guid.Empty);
        }

        public Task SettleAsync(Guid reservation, long input, long output)
        {
            Settled = (input, output);
            return Task.CompletedTask;
        }
    }

    private sealed class Claude(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, JsonNode Body)> Asked { get; } = [];

        public CloudModel Model() => new(new HttpClient(this), "a-key", new Uri("https://claude.test/"), Budget);

        public Purse Budget { get; init; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Asked.Add((request, JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!));
            return answer(request);
        }
    }
}
