// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Data;
using Fbmcp.Messages.Drafts;

namespace Fbmcp.Messages.Tests;

/// <summary>
/// Drafts with a real model. It runs only with <c>FBMCP_MESSAGES_AI_URL</c> and <c>FBMCP_MESSAGES_CASES</c>, a JSON list of
/// conversations, and writes a line with the draft of each to <c>FBMCP_MESSAGES_DRAFTS_OUT</c> as soon as it is there.
/// </summary>
public sealed class DraftModelTests
{
    internal sealed record Case(string Id, ThreadHouse House, IReadOnlyList<Turn> Talk);

    [Fact]
    public async Task A_real_model_drafts_answers()
    {
        if (Environment.GetEnvironmentVariable("FBMCP_MESSAGES_AI_URL") is not { Length: > 0 } url)
        {
            return;
        }
        string to = Environment.GetEnvironmentVariable("FBMCP_MESSAGES_DRAFTS_OUT")!;
        List<Case> cases = JsonSerializer.Deserialize<List<Case>>(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("FBMCP_MESSAGES_CASES")!), CrudHost.Json)!;
        var api = new MessagesApi { Ai = url, RealModel = true };
        await api.InitializeAsync();
        try
        {
            HttpClient c = api.As("host");
            foreach (Case one in cases)
            {
                api.Crud.Talk(one.Id, "host").Known = one.House;
                foreach (Turn t in one.Talk)
                {
                    api.Time.Now += TimeSpan.FromSeconds(1);
                    api.Crud.Say(one.Id, t.From == "guest" ? MessageFrom.Guest : MessageFrom.Owner, t.Text, api.Time.Now);
                }
                await api.Read();
                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                await api.Do<DraftWork>(w => w.NextAsync(new Uri(url), CancellationToken.None));
                double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalSeconds;
                JsonElement detail = JsonDocument.Parse(await c.GetStringAsync("/api/v1/conversations/" + one.Id)).RootElement;
                await File.AppendAllTextAsync(to, JsonSerializer.Serialize(new { one.Id, seconds, urgent = detail.GetProperty("conversation").GetProperty("urgent"), draft = detail.GetProperty("draft") }, CrudHost.Json) + "\n");
            }
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }
}
