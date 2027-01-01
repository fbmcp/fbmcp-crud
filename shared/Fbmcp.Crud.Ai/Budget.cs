// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Fbmcp.Crud.Ai;

/// <summary>What questions to a model that costs money are paid from. No such model can be asked without one.</summary>
public interface IBudget
{
    /// <summary>Sets tokens aside for one question.</summary>
    /// <exception cref="ModelDownException">Nothing is left this month, or the use cannot be counted. The work waits.</exception>
    Task<Guid> ReserveAsync(string model, long tokens, CancellationToken ct);

    /// <summary>Replaces what was set aside by what was used. When it does not arrive, what was set aside stays counted.</summary>
    Task SettleAsync(Guid reservation, long input, long output);
}

/// <summary>The monthly budget of the installation, which fbmcp-c keeps. The assistant is paid from it too.</summary>
/// <param name="http">Its base address is fbmcp-c, which knows this service by its certificate.</param>
/// <param name="who">The name that the admins see the use under.</param>
public sealed class InstallationBudget(HttpClient http, string who) : IBudget
{
    private const string Path = "/internal/v1/assistant-usage/reservations";
    private const int Tries = 3;

    public async Task<Guid> ReserveAsync(string model, long tokens, CancellationToken ct)
    {
        Reserved? r;
        try
        {
            using HttpResponseMessage answer = await SendAsync(Path, new { userId = who, userName = who, model, tokens, dailyTokens = 0 }, ct);
            answer.EnsureSuccessStatusCode();
            r = await answer.Content.ReadFromJsonAsync<Reserved>(ct);
        }
        catch (Exception e) when (Unavailable(e) && !ct.IsCancellationRequested)
        {
            throw new ModelDownException("The use of the model cannot be counted, so it is not asked.", e);
        }
        return r?.Id ?? throw new ModelDownException("The AI budget of this month is used up.");
    }

    public async Task SettleAsync(Guid reservation, long input, long output)
    {
        for (int attempt = 1; attempt <= Tries; attempt++)
        {
            try
            {
                using HttpResponseMessage answer = await SendAsync($"{Path}/{reservation}/settle", new { inputTokens = input, outputTokens = output }, CancellationToken.None);
                // Not found: an earlier try arrived, and only its answer was lost.
                if (answer.IsSuccessStatusCode || answer.StatusCode == HttpStatusCode.NotFound)
                {
                    return;
                }
            }
            catch (Exception e) when (Unavailable(e))
            {
                // Tried again; after the last try what was set aside stays counted.
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), CancellationToken.None);
        }
    }

    private async Task<HttpResponseMessage> SendAsync<T>(string path, T body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        return await http.SendAsync(request, ct);
    }

    private static bool Unavailable(Exception e) => e is HttpRequestException or JsonException or OperationCanceledException;

    private sealed record Reserved(Guid? Id);
}
