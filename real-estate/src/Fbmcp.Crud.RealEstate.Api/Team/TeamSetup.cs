// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth;
using Fbmcp.Auth.Identity;
using Fbmcp.Crud.RealEstate.Api.Web;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>Registers what works for the people who help owners.</summary>
internal static class TeamSetup
{
    public static void AddServices(IServiceCollection s)
    {
        s.AddHttpContextAccessor();
        s.AddScoped<IOwnAccount, OwnAccount>();
        s.AddScoped<TeamAccess>();
        s.AddScoped<TeamService>();
        s.AddScoped<InvitationService>();
        s.AddScoped<InvitationAcceptance>();
        s.AddScoped<HouseSharing>();
        s.AddScoped<CoOwnerService>();
        s.AddScoped<SupportService>();
        s.AddScoped<SupportDesk>();
        s.AddScoped<CodeService>();
        s.AddScoped<CleaningService>();
        s.AddScoped<AssignedHouseService>();
        s.AddScoped<AssignedCleaningService>();
        s.AddScoped<AssignedTaskService>();
        s.AddScoped<TeamWork>();
        s.AddHttpClient<IPortalMail, PortalMail>((sp, http) =>
        {
            // Read when first used, so the tests' settings count too.
            string? url = sp.GetRequiredService<IConfiguration>()["Accounts:Url"];
            http.BaseAddress = string.IsNullOrWhiteSpace(url) ? null : new Uri(url.TrimEnd('/') + "/");
            http.Timeout = TimeSpan.FromSeconds(20);
        }).ToService(ServiceNames.Accounts);
        s.AddHostedService<TeamWorker>();
    }

    public static void Map(RouteGroupBuilder api)
    {
        TeamEndpoints.Map(api);
        CodeEndpoints.Map(api);
        CleaningEndpoints.Map(api);
        AssignedEndpoints.Map(api);
        SupportEndpoints.Map(api);
    }
}
