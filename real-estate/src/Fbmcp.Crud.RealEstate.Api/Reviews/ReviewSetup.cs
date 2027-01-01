// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Identity;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>Registers what works with the guests' reviews.</summary>
internal static class ReviewSetup
{
    public static void AddServices(IServiceCollection s, IConfiguration config)
    {
        // Read when first used, so the tests' settings count too.
        s.AddSingleton(_ => ReviewAiOptions.Read(config));
        s.AddScoped<ReviewService>();
        s.AddScoped<ReviewWork>();
        // A long review on a server without a graphics card.
        s.AddHttpClient<ReviewModel>(http => http.Timeout = TimeSpan.FromMinutes(3)).ToModelServers();
        if (ReviewAiOptions.Read(config).Enabled)
        {
            s.AddHostedService<ReviewWorker>();
        }
    }
}
