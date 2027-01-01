// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth.Identity;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Schools.Data;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
if (DatabaseSetup.IsAsked(args))
{
    await CrudHost.SetUpDatabaseAsync<SchoolsDbContext>(builder.Configuration, new RowRules(), o => new(o));
    return;
}

builder.AddServiceIdentity();
IServiceCollection s = builder.Services;
s.AddCrudHosting<SchoolsDbContext>(builder.Configuration, new RowRules(), new CrudApiInfo("fbmcp-crud schools API", "A school's own records. Not built yet: this is the skeleton."));

WebApplication app = builder.Build();
// The /api/v1 group is signed-in only; the schools endpoints are mapped on it when they are built.
_ = await app.UseCrudHostingAsync(new Dictionary<string, string>());

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
