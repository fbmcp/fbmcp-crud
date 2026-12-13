// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>For <c>dotnet ef migrations add</c>: no database is opened.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<RealEstateDbContext>
{
    public RealEstateDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<RealEstateDbContext>()
            .UseNpgsql("Host=localhost;Database=fbmcp_crud_real_estate")
            .UseSnakeCaseNamingConvention()
            .Options);
}
