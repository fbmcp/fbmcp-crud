// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fbmcp.Crud.Schools.Data;

/// <summary>For <c>dotnet ef migrations add</c>: no database is opened.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<SchoolsDbContext>
{
    public SchoolsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SchoolsDbContext>()
            .UseNpgsql("Host=localhost;Database=fbmcp_crud_schools")
            .UseSnakeCaseNamingConvention()
            .Options);
}
