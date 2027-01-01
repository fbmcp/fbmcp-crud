// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>Registers what works with the booking platforms.</summary>
internal static class ChannelSetup
{
    /// <summary>The name of the HTTP client that fetches files, without a key.</summary>
    public const string FilesClient = "channex-files";

    public static void AddServices(IServiceCollection s, IConfiguration config)
    {
        // Read when first used, so the tests' settings count too.
        s.AddSingleton(_ => ChannexOptions.Read(config));
        s.AddSingleton<ChannelCalls>();
        s.AddSingleton<ChannelWake>();
        s.AddScoped<ChannelService>();
        s.AddScoped<ChannelAnnouncements>();
        s.AddScoped<ChannelSchedule>();
        s.AddScoped<ChannelClaims>();
        s.AddScoped<ChannelReceiver>();
        s.AddScoped<ChannelAccounts>();
        s.AddScoped<ChannelRequests>();
        s.AddScoped<ChannelSender>();
        s.AddScoped<ChannelReader>();
        s.AddScoped<ChannelUpkeep>();
        s.AddScoped<ChannelReviews>();
        s.AddScoped<ChannelMessages>();
        s.AddScoped<ChannelLeftovers>();
        s.AddHttpClient<ChannexClient>((sp, http) =>
            {
                ChannexOptions o = sp.GetRequiredService<ChannexOptions>();
                http.BaseAddress = o.BaseUrl;
                http.Timeout = TimeSpan.FromSeconds(30);
                http.DefaultRequestHeaders.Add("user-api-key", o.ApiKey);
            })
            // A redirect would carry the key to another address.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        // Where Channex keeps the files of messages. It gets no key.
        s.AddHttpClient(FilesClient, http => http.Timeout = TimeSpan.FromSeconds(30));
        if (ChannexOptions.Read(config).Enabled)
        {
            s.AddHostedService<ChannelWorker>();
        }
    }
}
