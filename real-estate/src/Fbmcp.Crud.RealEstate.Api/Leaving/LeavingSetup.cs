// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Api.Leaving;

/// <summary>Registers what deletes people: those who close their account, guests who ask for it, and guests whose time is over.</summary>
internal static class LeavingSetup
{
    public static void AddServices(IServiceCollection s, IConfiguration config)
    {
        s.AddSingleton(KeepingOptions.Read(config));
        s.AddScoped<GuestRights>();
        s.AddDailyDeletion<KeepingWork>();
        s.AddLeavers<HousesLeaver>(config["Accounts:Url"]);
    }
}
