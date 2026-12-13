// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Hotels.Data;
using Microsoft.EntityFrameworkCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

IServiceCollection s = builder.Services;
s.AddDbContext<HotelsDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Database"))
    .UseSnakeCaseNamingConvention());
s.AddCrudHosting<HotelsDbContext>(builder.Configuration, new CrudApiInfo("fbmcp-crud hotels API", "A hotel's own records. Not built yet: this is the skeleton."));

WebApplication app = builder.Build();
// The /api/v1 group is signed-in only; the hotels endpoints are mapped on it when they are built.
_ = await app.UseCrudHostingAsync<HotelsDbContext>();

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
