// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fbmcp.Crud.Hotels.Data;

/// <summary>For <c>dotnet ef migrations add</c>: no database is opened.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<HotelsDbContext>
{
    public HotelsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<HotelsDbContext>()
            .UseNpgsql("Host=localhost;Database=fbmcp_crud_hotels")
            .UseSnakeCaseNamingConvention()
            .Options);
}
